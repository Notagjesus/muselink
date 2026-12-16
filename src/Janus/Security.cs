using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Janus;

// Security additions (0.7.0, Ivan approved all 2026-12-16). Default-safe:
// signed requests OFF (bearer pairing unchanged), sensitive gate ON,
// proximity OFF, banking/password blocklist ON and not overridden by
// trusted mode. Audit records categories/decisions/counts only.

internal static class SecurityService
{
    public static readonly string[] DefaultBlockedProcesses =
    {
        "keepass", "keepassxc", "1password", "bitwarden", "lastpass",
        "dashlane", "nordpass", "protonpass", "enpass", "roboform"
    };

    public static readonly string[] DefaultBlockedTitles =
    {
        "bank", "banking", "paypal", "interac", "scotiabank", "rbc",
        "bmo", "cibc", "tangerine", "password manager", "vaultwarden"
    };

    public static bool IsBlocked(AppConfig config, string process, string title)
    {
        var processes = DefaultBlockedProcesses
            .Concat(config.BlockedProcesses ?? new List<string>());
        if (!string.IsNullOrWhiteSpace(process) &&
            processes.Any(p => process.Contains(p, StringComparison.OrdinalIgnoreCase)))
            return true;
        var titles = DefaultBlockedTitles
            .Concat(config.BlockedTitles ?? new List<string>());
        return !string.IsNullOrWhiteSpace(title) &&
            titles.Any(t => title.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    public static string RedactTitle(AppConfig config, string process, string title) =>
        IsBlocked(config, process, title) ? "[blocked]" : title;

    // Sensitive categories: buy/send/delete/install. Keyword scan of
    // commands / element names; confirmation is local, timeout=deny.
    private static readonly (string Category, string[] Words)[] SensitiveWords =
    {
        ("delete", new[] { "remove-item", "rmdir", "del ", "erase ", "format ",
            "rm -", "shred", "wipe", "uninstall" }),
        ("install", new[] { "winget install", "choco install", "msiexec",
            "install-package", "setup.exe", "installer" }),
        ("send", new[] { "send-mailmessage", "sendmail", "smtp", "curl -t",
            "invoke-restmethod -method post", "invoke-webrequest -method post" }),
        ("buy", new[] { "checkout", "purchase", "buy now", "place order", "pay now" })
    };

    public static string SensitiveCategory(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string lower = text.ToLowerInvariant();
        foreach (var (category, words) in SensitiveWords)
            if (words.Any(w => lower.Contains(w))) return category;
        return null;
    }

    // Set by MainForm; shows a local dialog, returns the decision.
    public static Func<string, bool> ConfirmLocally;

    public static void Gate(AppConfig config, string category, string what)
    {
        if (category == null || !config.SensitiveGateEnabled) return;
        bool approved = false;
        try { approved = ConfirmLocally?.Invoke(
            $"Your Muse wants to do a sensitive action ({category}): {what}\n\nAllow it once?") ?? false; }
        catch { approved = false; }
        AuditLog.Write($"SENSITIVE category={category} approved={approved}");
        if (!approved)
            throw new UnauthorizedAccessException(
                $"sensitive action ({category}) was not confirmed locally");
    }

    public static void GateText(AppConfig config, string text, string what) =>
        Gate(config, SensitiveCategory(text), what);
}

// Device keypair (ECDH P-256 for E2E, DPAPI private key) plus the
// registered Muse signing key (ECDSA P-256, public only on the PC).
internal static class DeviceKeys
{
    private static readonly object Gate = new();
    private static ECDiffieHellman _device;

    private static string KeyPath =>
        Path.Combine(AppConfig.DataDirectory, "device-key.dpapi");

    public static ECDiffieHellman Device
    {
        get
        {
            lock (Gate)
            {
                if (_device != null) return _device;
                Directory.CreateDirectory(AppConfig.DataDirectory);
                _device = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                if (File.Exists(KeyPath))
                {
                    try
                    {
                        byte[] pkcs8 = ProtectedData.Unprotect(
                            File.ReadAllBytes(KeyPath), null,
                            DataProtectionScope.CurrentUser);
                        _device.ImportPkcs8PrivateKey(pkcs8, out _);
                        return _device;
                    }
                    catch { _device = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256); }
                }
                byte[] protectedBytes = ProtectedData.Protect(
                    _device.ExportPkcs8PrivateKey(), null,
                    DataProtectionScope.CurrentUser);
                File.WriteAllBytes(KeyPath, protectedBytes);
                AuditLog.Write("SECURITY device keypair created");
                return _device;
            }
        }
    }

    public static string DevicePublicKeyBase64 =>
        Convert.ToBase64String(Device.PublicKey.ExportSubjectPublicKeyInfo());

    public static string Fingerprint(string publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64)) return null;
        try
        {
            byte[] hash = SHA256.HashData(Convert.FromBase64String(publicKeyBase64));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        catch { return null; }
    }

    // Signed-request verification with replay protection.
    private static readonly Dictionary<string, DateTimeOffset> Nonces = new();

    public static bool VerifySigned(AppConfig config, string method, string path,
        byte[] body, Dictionary<string, string> headers, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(config.MusePublicKey))
        {
            error = "signed requests required but no Muse key registered";
            return false;
        }
        if (!headers.TryGetValue("X-MuseLink-Timestamp", out string tsText) ||
            !headers.TryGetValue("X-MuseLink-Nonce", out string nonce) ||
            !headers.TryGetValue("X-MuseLink-Signature", out string signature))
        {
            error = "signed request headers missing";
            return false;
        }
        if (!long.TryParse(tsText, out long ts) ||
            Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) > 300)
        {
            error = "signed request timestamp outside 5-minute window";
            return false;
        }
        lock (Nonces)
        {
            var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
            foreach (string old in Nonces.Where(kv => kv.Value < cutoff)
                         .Select(kv => kv.Key).ToList())
                Nonces.Remove(old);
            if (Nonces.ContainsKey(nonce))
            {
                error = "signed request nonce replayed";
                return false;
            }
            Nonces[nonce] = DateTimeOffset.UtcNow;
        }
        string bodyHash = Convert.ToHexString(SHA256.HashData(body ?? Array.Empty<byte>()))
            .ToLowerInvariant();
        string payload = $"{tsText}.{nonce}.{method}.{path}.{bodyHash}";
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(
                Convert.FromBase64String(config.MusePublicKey), out _);
            bool ok = ecdsa.VerifyData(Encoding.UTF8.GetBytes(payload),
                Convert.FromBase64String(signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
            if (!ok) error = "signed request signature invalid";
            return ok;
        }
        catch
        {
            error = "signed request signature invalid";
            return false;
        }
    }
}

// E2E envelope: ECDH P-256 + HKDF-SHA256 + AES-256-GCM. Inner
// method/path/body and the response body are encrypted; the outer
// /e2e path, bearer header, timing, and sizes are not.
internal static class E2eService
{
    private static byte[] DeriveKey(string ephemeralPublicKeyBase64)
    {
        using var ephemeral = ECDiffieHellman.Create();
        ephemeral.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(ephemeralPublicKeyBase64), out _);
        byte[] shared = DeviceKeys.Device.DeriveKeyMaterial(ephemeral.PublicKey);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32,
            salt: new byte[32], info: Encoding.UTF8.GetBytes("MuseLink E2E"));
    }

    public static (string Method, string Path, byte[] Body, byte[] Key) Decrypt(JsonElement root)
    {
        string ephemeral = WishlistJson.Req(root, "ephemeralPublicKey", 4096);
        byte[] nonce = Convert.FromBase64String(WishlistJson.Req(root, "nonce", 128));
        byte[] cipher = Convert.FromBase64String(
            WishlistJson.Req(root, "ciphertext", 2 * 1024 * 1024));
        byte[] key = DeriveKey(ephemeral);
        byte[] plain = AesGcmDecrypt(key, nonce, cipher);
        using var doc = JsonDocument.Parse(plain);
        string method = doc.RootElement.GetProperty("method").GetString();
        string path = doc.RootElement.GetProperty("path").GetString();
        byte[] body = Array.Empty<byte>();
        if (doc.RootElement.TryGetProperty("body", out var bodyElement) &&
            bodyElement.ValueKind != JsonValueKind.Null)
            body = Encoding.UTF8.GetBytes(bodyElement.GetRawText());
        AuditLog.Write($"E2E request bytes={cipher.Length}");
        return (method, path, body, key);
    }

    public static object EncryptResponse(byte[] key, int status,
        string contentType, byte[] body)
    {
        string inner = JsonSerializer.Serialize(new
        {
            status,
            contentType,
            bodyBase64 = Convert.ToBase64String(body)
        });
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = AesGcmEncrypt(key, nonce, Encoding.UTF8.GetBytes(inner));
        return new
        {
            ok = true,
            nonce = Convert.ToBase64String(nonce),
            ciphertext = Convert.ToBase64String(cipher)
        };
    }

    private static byte[] AesGcmEncrypt(byte[] key, byte[] nonce, byte[] plain)
    {
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        return cipher.Concat(tag).ToArray();
    }

    private static byte[] AesGcmDecrypt(byte[] key, byte[] nonce, byte[] cipherWithTag)
    {
        if (cipherWithTag.Length < 16) throw new ArgumentException("ciphertext too short");
        byte[] cipher = cipherWithTag[..^16];
        byte[] tag = cipherWithTag[^16..];
        byte[] plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }
}

// Home-network proximity gate (Shaun's final call 2026-12-16: clean
// and straightforward only — same-Wi-Fi/home-network check, no
// heartbeat, no Bluetooth/NFC/QR). Fingerprint = hash of SSID/BSSID
// (netsh, where available) + gateway IP/MAC (where available).
// Honest limit: proves the PC is on the home network, not that the
// owner or phone is present. A signed LAN heartbeat from the Muse
// phone app is a hoped-for Meta addition (see ROADMAP/VISION), not
// built and with no UI option in this build.
internal static class HomeNetwork
{
    private static readonly object Gate = new();
    private static string _cachedFingerprint;
    private static DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    [System.Runtime.InteropServices.DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] mac, ref int macLength);

    public static string CurrentFingerprint()
    {
        lock (Gate)
        {
            if (_cachedFingerprint != null &&
                DateTimeOffset.Now - _cachedAt < TimeSpan.FromSeconds(30))
                return _cachedFingerprint;
            _cachedFingerprint = Compute();
            _cachedAt = DateTimeOffset.Now;
            return _cachedFingerprint;
        }
    }

    private static string Compute()
    {
        var parts = new List<string>();
        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = "wlan show interfaces",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var process = System.Diagnostics.Process.Start(startInfo);
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            foreach (string line in output.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                    parts.Add(trimmed.ToLowerInvariant());
            }
        }
        catch { /* wired PC: gateway only */ }
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface
                         .GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus !=
                    System.Net.NetworkInformation.OperationalStatus.Up) continue;
                foreach (var gateway in nic.GetIPProperties().GatewayAddresses)
                {
                    string ip = gateway.Address.ToString();
                    parts.Add("gateway:" + ip);
                    try
                    {
                        uint dest = BitConverter.ToUInt32(
                            gateway.Address.GetAddressBytes(), 0);
                        var mac = new byte[6];
                        int length = mac.Length;
                        if (SendARP(dest, 0, mac, ref length) == 0 && length > 0)
                            parts.Add("gatewaymac:" + Convert.ToHexString(mac[..length]));
                    }
                    catch { }
                }
            }
        }
        catch { }
        if (parts.Count == 0) return null;
        return Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(string.Join("|", parts.OrderBy(p => p)))))
            .ToLowerInvariant();
    }

    public static bool HomeSeen(AppConfig config)
    {
        string current = CurrentFingerprint();
        return current != null &&
            !string.IsNullOrWhiteSpace(config.HomeNetworkFingerprint) &&
            string.Equals(current, config.HomeNetworkFingerprint,
                StringComparison.OrdinalIgnoreCase);
    }

    public static bool Paused(AppConfig config) =>
        config.ProximityGateEnabled && !HomeSeen(config);

    // First enable learns the current network as home.
    public static void LearnIfNeeded(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.HomeNetworkFingerprint))
        {
            config.HomeNetworkFingerprint = CurrentFingerprint() ?? "";
            config.Save();
            AuditLog.Write("SECURITY home network learned");
        }
    }
}

// Update check: fetch a user-configured https manifest, compare
// version + expected SHA-256. Never auto-installs; unsigned build.
internal static class UpdateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<object> CheckAsync(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.UpdateManifestUrl))
            throw new ArgumentException("no update manifest URL configured in MuseLink");
        if (!Uri.TryCreate(config.UpdateManifestUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("update manifest URL must be https");
        string json = await Http.GetStringAsync(uri);
        using var doc = JsonDocument.Parse(json);
        string version = doc.RootElement.TryGetProperty("version", out var v)
            ? v.GetString() : null;
        string url = doc.RootElement.TryGetProperty("url", out var u)
            ? u.GetString() : null;
        string sha256 = doc.RootElement.TryGetProperty("sha256", out var s)
            ? s.GetString() : null;
        bool available = version != null &&
            string.Compare(version, Program.Version, StringComparison.Ordinal) > 0;
        AuditLog.Write($"UPDATE check available={available}");
        return new
        {
            ok = true,
            currentVersion = Program.Version,
            latestVersion = version,
            updateAvailable = available,
            url,
            sha256,
            note = "unsigned build; verify SHA-256 before installing; never auto-installed"
        };
    }
}
