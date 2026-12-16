using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Janus;

internal static class Program
{
    public const string AppName = "MuseLink";
    public const string Version = "0.7.0";
    public const string CreditLine =
        "MuseLink (Project Janus) — created by Ivan Shaw with Deadalus (Muse), a team effort. " +
        "Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google. " +
        "Credit requested if this idea is adopted; no payment requested.";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "MuseLinkPrototypeSingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("MuseLink is already running. Check the system tray.",
                AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Guard: a UI-thread fault (e.g. tray tooltip limits) must not
        // take the doorway down with an unhandled-exception dialog.
        // Log exception type only — messages can carry user data.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            AuditLog.Write($"UI exception swallowed type={e.Exception.GetType().Name}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AuditLog.Write($"Unhandled exception type={e.ExceptionObject?.GetType().Name ?? "unknown"}");
        Application.Run(new MainForm());
    }
}

internal sealed class AppConfig
{
    [JsonIgnore]
    public string Token { get; set; } = "";

    // Stored only as Windows DPAPI-protected bytes for the current user.
    public string TokenProtected { get; set; } = "";
    // Default ON: a fresh token every launch, so a leaked token dies with
    // the session. Ivan can untick it in the UI if re-pairing annoys.
    public bool RotateTokenOnStartup { get; set; } = true;
    // Trusted mode (Phase 1.6): default OFF. When Ivan turns it on, all
    // grants stay live while the paired token is active, across restarts.
    // Any token rotation turns it off until re-enabled after re-pairing.
    public bool TrustedMode { get; set; } = false;
    public string BindAddress { get; set; } = "127.0.0.1";
    // MuseLink's own relay tunnel (optional): default OFF until paired.
    // The supported route for friends today is Tailscale Serve (see
    // FIRST-RUN.txt); Tailscale is never bundled with MuseLink.
    // RelayUrl is wss://host (the /tunnel path is appended). DeviceId is a
    // stable public identifier for this PC on the relay; the token stays
    // the secret.
    public bool TunnelEnabled { get; set; } = false;
    // Direct powers (0.5.0): folders the user approves locally for file
    // access and command working directories. Default none.
    public List<ApprovedRoot> ApprovedRoots { get; set; } = new();
    public string RelayUrl { get; set; } = "";
    // Security (0.7.0): signed requests off by default (bearer pairing
    // unchanged), sensitive gate on, home-network proximity gate off,
    // banking/password blocklist always on (trusted cannot override).
    public bool RequireSignedRequests { get; set; } = false;
    public string MusePublicKey { get; set; } = "";
    public bool SensitiveGateEnabled { get; set; } = true;
    public bool ProximityGateEnabled { get; set; } = false;
    public string HomeNetworkFingerprint { get; set; } = "";
    public string UpdateManifestUrl { get; set; } = "";
    public List<string> BlockedProcesses { get; set; } = new();
    public List<string> BlockedTitles { get; set; } = new();
    public string DeviceId { get; set; } = "";
    public int Port { get; set; } = 8765;

    // Product renamed Janus -> MuseLink in 0.5.1 (Project Janus).
    // Data lives in %APPDATA%\MuseLink; a legacy %APPDATA%\Janus
    // folder is migrated (copied, never deleted, never overwriting)
    // on first run so token/settings/jobs survive the rename.
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MuseLink");

    public static string LegacyDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Janus");

    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string AuditLogPath => Path.Combine(DataDirectory, "audit.log");

    public static AppConfig LoadOrCreate()
    {
        bool migrated = MigrateLegacyDataDirectory();
        Directory.CreateDirectory(DataDirectory);
        if (migrated)
            AuditLog.Write("MIGRATED data from legacy Janus folder to MuseLink folder (legacy kept)");
        AppConfig config = null;
        try
        {
            if (File.Exists(ConfigPath))
                config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
        }
        catch
        {
            config = null;
        }

        config ??= new AppConfig();
        config.Token = UnprotectToken(config.TokenProtected);
        bool hadValidToken = !string.IsNullOrWhiteSpace(config.Token) && config.Token.Length >= 32;
        if (config.RotateTokenOnStartup || !hadValidToken)
        {
            // Fresh token each launch (unless opted out): the old token is
            // invalid immediately, and Deadalus must be re-paired through
            // the secure page. The token value is never logged.
            config.Token = GenerateToken();
            if (config.TrustedMode)
            {
                config.TrustedMode = false;
                AuditLog.Write("TRUSTED off reason=token-rotated-startup");
            }
            AuditLog.Write("TOKEN rotated reason=startup");
        }
        if (!IPAddress.TryParse(config.BindAddress, out _))
            config.BindAddress = "127.0.0.1";
        if (config.Port < 1024 || config.Port > 65535)
            config.Port = 8765;
        if (string.IsNullOrWhiteSpace(config.DeviceId))
            config.DeviceId = "muselink-" + Convert.ToHexString(
                RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        config.Save();
        return config;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        TokenProtected = ProtectToken(Token);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigPath, json);
    }

    // 0.5.1 rename migration: if %APPDATA%\MuseLink has no
    // config.json yet but the legacy %APPDATA%\Janus folder does,
    // copy the whole legacy tree (config.json with the DPAPI token,
    // audit.log, jobs) into the new folder. Existing files in the
    // new folder are never overwritten and the legacy folder is
    // left in place, so nothing is lost if this is interrupted.
    // The DPAPI token is protected for the current Windows user,
    // so it stays valid after the copy. Returns true if it copied.
    private static bool MigrateLegacyDataDirectory()
    {
        try
        {
            string legacyConfig = Path.Combine(LegacyDataDirectory, "config.json");
            if (!File.Exists(legacyConfig)) return false;
            if (File.Exists(ConfigPath)) return false;
            CopyTreeNoOverwrite(LegacyDataDirectory, DataDirectory);
            return File.Exists(ConfigPath);
        }
        catch
        {
            // Migration must never block startup; worst case the app
            // starts fresh in the new folder and the legacy folder
            // is still there untouched.
            return false;
        }
    }

    private static void CopyTreeNoOverwrite(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            string target = Path.Combine(destination, Path.GetFileName(file));
            if (!File.Exists(target))
                File.Copy(file, target);
        }
        foreach (string dir in Directory.GetDirectories(source))
            CopyTreeNoOverwrite(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    private static string ProtectToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "";
        byte[] plain = Encoding.UTF8.GetBytes(token);
        byte[] protectedBytes = ProtectedData.Protect(
            plain, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string UnprotectToken(string protectedToken)
    {
        if (string.IsNullOrWhiteSpace(protectedToken)) return "";
        try
        {
            byte[] protectedBytes = Convert.FromBase64String(protectedToken);
            byte[] plain = ProtectedData.Unprotect(
                protectedBytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "";
        }
    }

    public static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

internal static class AuditLog
{
    private static readonly object Gate = new();
    private static string _lastHash;

    // Tamper-evident hash chain (0.7.0): each line carries prev= and
    // hash=SHA256(prev + line). Legacy pre-chain lines are skipped by
    // verification and counted.
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppConfig.DataDirectory);
            lock (Gate)
            {
                _lastHash ??= ReadLastHash();
                string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {message}";
                string hash = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(_lastHash + line))).ToLowerInvariant();
                File.AppendAllText(AppConfig.AuditLogPath,
                    $"{line} prev={_lastHash[..16]} hash={hash}{Environment.NewLine}");
                _lastHash = hash;
            }
        }
        catch
        {
            // Auditing must never crash the control app.
        }
    }

    private static string ReadLastHash()
    {
        try
        {
            if (!File.Exists(AppConfig.AuditLogPath)) return new string('0', 64);
            string last = File.ReadLines(AppConfig.AuditLogPath).LastOrDefault() ?? "";
            int at = last.LastIndexOf(" hash=", StringComparison.Ordinal);
            if (at >= 0)
            {
                string hash = last[(at + 6)..].Trim();
                if (hash.Length == 64) return hash;
            }
        }
        catch { }
        return new string('0', 64);
    }

    public static object Verify()
    {
        lock (Gate)
        {
            if (!File.Exists(AppConfig.AuditLogPath))
                return new { ok = true, lines = 0, chained = 0, legacy = 0, valid = true };
            string[] lines = File.ReadAllLines(AppConfig.AuditLogPath);
            string prev = new string('0', 64);
            int chained = 0, legacy = 0, firstBad = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                int hashAt = line.LastIndexOf(" hash=", StringComparison.Ordinal);
                int prevAt = line.LastIndexOf(" prev=", StringComparison.Ordinal);
                if (hashAt < 0 || prevAt < 0 || prevAt > hashAt)
                {
                    if (chained == 0) { legacy++; continue; }
                    firstBad = i + 1; break;
                }
                string body = line[..prevAt];
                string claimedPrev = line[(prevAt + 6)..hashAt];
                string claimedHash = line[(hashAt + 6)..].Trim();
                string expected = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(prev + body))).ToLowerInvariant();
                if (claimedPrev != prev[..16] || claimedHash != expected)
                {
                    firstBad = i + 1; break;
                }
                prev = claimedHash;
                chained++;
            }
            AuditLog.Write($"AUDIT verify chained={chained} valid={firstBad < 0}");
            return new
            {
                ok = true, lines = lines.Length, chained, legacy,
                valid = firstBad < 0,
                firstBadLine = firstBad < 0 ? (int?)null : firstBad
            };
        }
    }
}

internal sealed class SessionManager
{
    private readonly object _gate = new();
    private DateTimeOffset? _expiresAt;
    private bool _untimed;
    private bool _screenInput;
    private bool _build;
    private bool _download;
    private bool _run;
    private bool _worker;
    private bool _files;
    private bool _clipboard;
    private bool _exec;
    private bool _shell;
    private bool _eyes;
    private bool _ui;
    private bool _events;
    private bool _vault;
    private bool _trusted;
    private bool _paused;

    // Raised when grants stop for any reason, so jobs can be killed too.
    public event Action<string> Stopped;

    // Untimed means "until stopped locally"; it is held only in memory,
    // so every app start still begins with all grants off.
    public bool Paused
    {
        get { lock (_gate) return _paused; }
    }

    public void SetPaused(bool paused, string reason)
    {
        lock (_gate) _paused = paused;
        AuditLog.Write($"SESSION {(paused ? "paused" : "resumed")} reason={reason}");
    }

    private bool ActiveLocked =>
        !_paused && (_trusted ||
        ((_screenInput || _build || _download || _run || _worker || _files || _clipboard || _exec || _shell || _eyes || _ui || _events || _vault) &&
        (_untimed || (_expiresAt.HasValue && _expiresAt.Value > DateTimeOffset.Now))));

    // Back-compat: Phase 1 "control" means the screen+input grant.
    public bool IsActive
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _screenInput); }
    }

    public bool BuildAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _build); }
    }

    public bool DownloadAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _download); }
    }

    public bool TrustedMode
    {
        get { lock (_gate) return _trusted; }
    }

    public bool RunAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _run); }
    }

    public bool WorkerAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _worker); }
    }

    public bool FilesAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _files); }
    }

    public bool ClipboardAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _clipboard); }
    }

    public bool ExecAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _exec); }
    }

    public bool ShellAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _shell); }
    }

    public bool EyesAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _eyes); }
    }

    public bool UiAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _ui); }
    }

    public bool EventsAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _events); }
    }

    public bool VaultAllowed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _vault); }
    }

    public bool AnyActive
    {
        get { lock (_gate) return ActiveLocked; }
    }

    public DateTimeOffset? ExpiresAt
    {
        get { lock (_gate) return ActiveLocked && !_trusted && !_untimed ? _expiresAt : null; }
    }

    public bool Untimed
    {
        get { lock (_gate) return ActiveLocked && (_trusted || _untimed); }
    }

    public string Mode
    {
        get
        {
            lock (_gate)
                return !ActiveLocked ? null : _trusted ? "trusted" : _untimed ? "untimed" : "timed";
        }
    }

    public object GrantsDto()
    {
        lock (_gate)
        {
            bool active = ActiveLocked;
            return new
            {
                screenInput = active && (_trusted || _screenInput),
                build = active && (_trusted || _build),
                download = active && (_trusted || _download),
                run = active && (_trusted || _run),
                worker = active && (_trusted || _worker),
                files = active && (_trusted || _files),
                clipboard = active && (_trusted || _clipboard),
                exec = active && (_trusted || _exec),
                shell = active && (_trusted || _shell),
                eyes = active && (_trusted || _eyes),
                ui = active && (_trusted || _ui),
                events = active && (_trusted || _events),
                vault = active && (_trusted || _vault),
                trustedMode = _trusted,
                paused = _paused,
                expiresAt = active && !_trusted && !_untimed ? _expiresAt?.ToString("o") : null,
                untimed = active && (_trusted || _untimed),
                mode = !active ? null : _trusted ? "trusted" : _untimed ? "untimed" : "timed"
            };
        }
    }

    public void Allow(TimeSpan duration, bool screenInput, bool build, bool download, bool run, bool worker, bool files, bool clipboard, bool exec, bool shell, bool eyes, bool ui, bool events, bool vault)
    {
        lock (_gate)
        {
            _untimed = false;
            _expiresAt = DateTimeOffset.Now.Add(duration);
            _screenInput = screenInput;
            _build = build;
            _download = download;
            _run = run;
            _worker = worker;
            _files = files;
            _clipboard = clipboard;
            _exec = exec;
            _shell = shell;
            _eyes = eyes;
            _ui = ui;
            _events = events;
            _vault = vault;
        }
        AuditLog.Write($"SESSION allowed mode=timed minutes={duration.TotalMinutes:0} screenInput={screenInput} build={build} download={download} run={run} worker={worker} files={files} clipboard={clipboard} exec={exec} shell={shell} eyes={eyes} ui={ui} events={events} vault={vault}");
    }

    public void AllowUntimed(bool screenInput, bool build, bool download, bool run, bool worker, bool files, bool clipboard, bool exec, bool shell, bool eyes, bool ui, bool events, bool vault)
    {
        lock (_gate)
        {
            _untimed = true;
            _expiresAt = null;
            _screenInput = screenInput;
            _build = build;
            _download = download;
            _run = run;
            _worker = worker;
            _files = files;
            _clipboard = clipboard;
            _exec = exec;
            _shell = shell;
            _eyes = eyes;
            _ui = ui;
            _events = events;
            _vault = vault;
        }
        AuditLog.Write($"SESSION allowed mode=untimed screenInput={screenInput} build={build} download={download} run={run} worker={worker} files={files} clipboard={clipboard} exec={exec} shell={shell} eyes={eyes} ui={ui} events={events} vault={vault}");
    }

    public void SetTrusted(bool enabled, string reason)
    {
        lock (_gate)
        {
            _trusted = enabled;
            if (enabled)
            {
                _untimed = true;
                _expiresAt = null;
                _screenInput = _build = _download = _run = _worker = _files = _clipboard = _exec = _shell = _eyes = _ui = _events = _vault = true;
            }
        }
        AuditLog.Write($"TRUSTED {(enabled ? "on" : "off")} reason={reason}");
    }

    // disableTrusted=false is used on app exit so a persisted trusted
    // preference survives restart; Stop/kill/token rotation turn it off.
    public void Stop(string reason, bool disableTrusted = true)
    {
        bool wasActive;
        bool wasTrusted;
        lock (_gate)
        {
            wasActive = ActiveLocked;
            wasTrusted = _trusted;
            _expiresAt = null;
            _untimed = false;
            _paused = false;
            _screenInput = _build = _download = _run = _worker = _files = _clipboard = _exec = _shell = _eyes = _ui = _events = _vault = false;
            if (disableTrusted) _trusted = false;
        }
        if (disableTrusted && wasTrusted)
            AuditLog.Write($"TRUSTED off reason={reason}");
        AuditLog.Write($"SESSION stopped reason={reason} wasActive={wasActive}");
        try { Stopped?.Invoke(reason); } catch { }
    }
}

internal static class ScreenCapture
{
    public static Rectangle VirtualScreen => SystemInformation.VirtualScreen;

    public static byte[] CapturePng(int maxWidth = 1600)
    {
        var bounds = VirtualScreen;
        using var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }

        Bitmap output = bitmap;
        Bitmap scaled = null;
        try
        {
            if (bounds.Width > maxWidth)
            {
                int height = Math.Max(1, (int)Math.Round(bounds.Height * (maxWidth / (double)bounds.Width)));
                scaled = new Bitmap(maxWidth, height, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(scaled);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(bitmap, 0, 0, maxWidth, height);
                output = scaled;
            }

            using var stream = new MemoryStream();
            output.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
        finally
        {
            scaled?.Dispose();
        }
    }
}

internal static class InputController
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParamLow;
        public ushort ParamHigh;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    private static void Send(params Input[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
            throw new InvalidOperationException($"Windows rejected the input (Win32 error {Marshal.GetLastWin32Error()}).");
    }

    private static Input Mouse(uint flags, int dx = 0, int dy = 0, uint data = 0) => new()
    {
        Type = InputMouse,
        Union = new InputUnion
        {
            Mouse = new MouseInput { Dx = dx, Dy = dy, MouseData = data, Flags = flags }
        }
    };

    private static Input Key(ushort virtualKey, bool up = false, ushort scanCode = 0, bool unicode = false) => new()
    {
        Type = InputKeyboard,
        Union = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                ScanCode = scanCode,
                Flags = (up ? KeyUp : 0) | (unicode ? KeyUnicode : 0)
            }
        }
    };

    public static Point NormalizedToPixel(int x, int y)
    {
        var bounds = ScreenCapture.VirtualScreen;
        int px = bounds.Left + (int)Math.Round((bounds.Width - 1) * (x / 1000.0));
        int py = bounds.Top + (int)Math.Round((bounds.Height - 1) * (y / 1000.0));
        return new Point(px, py);
    }

    public static void MoveMouse(int x, int y)
    {
        // Normalized API coordinates are 0-1000. SendInput absolute
        // coordinates are 0-65535 across the whole virtual desktop.
        int dx = (int)Math.Round(x * 65.535);
        int dy = (int)Math.Round(y * 65.535);
        Send(Mouse(MouseMove | MouseAbsolute | MouseVirtualDesk, dx, dy));
    }

    public static void Click(string button, bool doubleClick)
    {
        (uint down, uint up) = button.ToLowerInvariant() switch
        {
            "left" => (MouseLeftDown, MouseLeftUp),
            "right" => (MouseRightDown, MouseRightUp),
            "middle" => (MouseMiddleDown, MouseMiddleUp),
            _ => throw new ArgumentException("button must be left, right, or middle")
        };

        Send(Mouse(down), Mouse(up));
        if (doubleClick)
        {
            Thread.Sleep(90);
            Send(Mouse(down), Mouse(up));
        }
    }

    public static void Scroll(int delta)
    {
        delta = Math.Clamp(delta, -2400, 2400);
        Send(Mouse(MouseWheel, data: unchecked((uint)delta)));
    }

    public static void TypeText(string text)
    {
        if (text.Length > 2000)
            throw new ArgumentException("text is limited to 2000 characters");

        foreach (char ch in text)
        {
            Send(Key(0, scanCode: ch, unicode: true),
                 Key(0, up: true, scanCode: ch, unicode: true));
        }
    }

    private static readonly Dictionary<string, ushort> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["backspace"] = 0x08, ["tab"] = 0x09, ["enter"] = 0x0D, ["return"] = 0x0D,
        ["shift"] = 0x10, ["ctrl"] = 0x11, ["control"] = 0x11, ["alt"] = 0x12,
        ["pause"] = 0x13, ["capslock"] = 0x14, ["escape"] = 0x1B, ["esc"] = 0x1B,
        ["space"] = 0x20, ["pageup"] = 0x21, ["pagedown"] = 0x22,
        ["end"] = 0x23, ["home"] = 0x24, ["left"] = 0x25, ["up"] = 0x26,
        ["right"] = 0x27, ["down"] = 0x28, ["printscreen"] = 0x2C,
        ["insert"] = 0x2D, ["delete"] = 0x2E, ["del"] = 0x2E,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["menu"] = 0x5D,
        ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73,
        ["f5"] = 0x74, ["f6"] = 0x75, ["f7"] = 0x76, ["f8"] = 0x77,
        ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B
    };

    private static ushort VirtualKeyFor(string key)
    {
        if (NamedKeys.TryGetValue(key, out ushort named)) return named;
        if (key.Length == 1)
        {
            char c = char.ToUpperInvariant(key[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
        }
        throw new ArgumentException("unsupported key; use a named key or one letter/digit");
    }

    public static void PressKey(string key, IEnumerable<string> modifiers)
    {
        var modifierKeys = (modifiers ?? Enumerable.Empty<string>())
            .Select(VirtualKeyFor).Distinct().ToList();
        ushort mainKey = VirtualKeyFor(key);

        foreach (ushort modifier in modifierKeys) Send(Key(modifier));
        try
        {
            Send(Key(mainKey), Key(mainKey, up: true));
        }
        finally
        {
            for (int i = modifierKeys.Count - 1; i >= 0; i--)
                Send(Key(modifierKeys[i], up: true));
        }
    }
}

internal sealed class ControlServer : IDisposable
{
    private readonly AppConfig _config;
    private readonly SessionManager _session;
    private readonly JobManager _jobs;
    private readonly OllamaWorker _worker = new();
    private readonly ExecService _exec = new();
    private readonly ShellSessions _shellSessions = new();
    private readonly EventFeed _events;
    private readonly SemaphoreSlim _concurrency = new(4, 4);
    private readonly object _rateGate = new();
    private readonly Queue<DateTimeOffset> _requestTimes = new();
    private TcpListener _listener;
    private CancellationTokenSource _cancellation;
    private Task _acceptLoop;

    public string LastError { get; private set; } = "";
    public static DateTimeOffset LastRequestAt { get; private set; } = DateTimeOffset.MinValue;
    public bool IsRunning => _listener != null;

    public ControlServer(AppConfig config, SessionManager session)
    {
        _config = config;
        _session = session;
        _jobs = new JobManager(session);
        _events = new EventFeed(config, session);
        EyesService.Config = config;
        // Kill switch / Stop / exit also stops running jobs/sessions/watchers.
        _session.Stopped += reason => { _jobs.CancelAll(reason); _worker.CancelAll(reason); _exec.CancelAll(reason); _shellSessions.CancelAll(reason); _events.StopWatchers(reason); };
    }

    public void Start()
    {
        Stop();
        LastError = "";
        var address = IPAddress.Parse(_config.BindAddress);
        _listener = new TcpListener(address, _config.Port);
        _listener.Start();
        _cancellation = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoop(_cancellation.Token));
        _events.Start();
        AuditLog.Write($"SERVER started bind={_config.BindAddress} port={_config.Port}");
    }

    public void Stop()
    {
        try { _events.Stop(); } catch { }
        try { _cancellation?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cancellation = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AuditLog.Write($"SERVER accept-error type={ex.GetType().Name}");
                break;
            }

            _ = Task.Run(() => HandleClient(client), CancellationToken.None);
        }
    }

    private bool RateLimitExceeded()
    {
        lock (_rateGate)
        {
            var cutoff = DateTimeOffset.Now.AddMinutes(-1);
            while (_requestTimes.Count > 0 && _requestTimes.Peek() < cutoff)
                _requestTimes.Dequeue();
            if (_requestTimes.Count >= 600) return true;
            _requestTimes.Enqueue(DateTimeOffset.Now);
            return false;
        }
    }

    private async Task HandleClient(TcpClient client)
    {
        string remote = "unknown";
        string method = "?";
        string path = "?";
        int status = 500;
        try
        {
            remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 10000;
            using var stream = client.GetStream();

            if (!await _concurrency.WaitAsync(0))
            {
                status = 503;
                await WriteJson(stream, status, new { ok = false, error = "server busy" });
                return;
            }

            try
            {
                if (RateLimitExceeded())
                {
                    status = 429;
                    await WriteJson(stream, status, new { ok = false, error = "rate limit exceeded" });
                    return;
                }

                var request = await ReadRequest(stream, IsAuthorizedHeaders);
                method = request.Method;
                path = request.Path;
                status = await Route(stream, request);
            }
            finally
            {
                _concurrency.Release();
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            status = ex is ArgumentException or JsonException ? 400 : 500;
            try
            {
                using var stream = client.GetStream();
                await WriteJson(stream, status, new { ok = false, error = SafeError(ex) });
            }
            catch { }
        }
        finally
        {
            // Never log headers, tokens, request bodies, typed text, or screenshots.
            if (path != "/health")
                AuditLog.Write($"HTTP remote={remote} method={method} path={path} status={status} session={_session.IsActive}");
            client.Dispose();
        }
    }

    private static string SafeError(Exception ex) =>
        ex is ArgumentException or JsonException ? ex.Message : "request failed";

    private sealed record HttpRequest(
        string Method, string Path, Dictionary<string, string> Headers, byte[] Body,
        Dictionary<string, string> Query, string RawPath = null);

    private bool IsAuthorizedHeaders(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Authorization", out string header))
            return false;
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        string supplied = header[prefix.Length..].Trim();
        byte[] suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(_config.Token));
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    private static async Task<HttpRequest> ReadRequest(
        NetworkStream stream, Func<Dictionary<string, string>, bool> isAuthorized)
    {
        var buffer = new List<byte>();
        var chunk = new byte[4096];
        int headerEnd = -1;

        while (buffer.Count <= 16384)
        {
            int read = await stream.ReadAsync(chunk, 0, chunk.Length);
            if (read == 0) break;
            for (int i = 0; i < read; i++) buffer.Add(chunk[i]);
            headerEnd = IndexOfHeaderEnd(buffer);
            if (headerEnd >= 0) break;
        }

        if (headerEnd < 0)
            throw new ArgumentException("request headers are missing or too large");

        string headerText = Encoding.ASCII.GetString(buffer.Take(headerEnd).ToArray());
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) throw new ArgumentException("empty request");

        string[] first = lines[0].Split(' ');
        if (first.Length != 3) throw new ArgumentException("invalid request line");
        string method = first[0].ToUpperInvariant();
        string[] pathParts = first[1].Split('?', 2);
        string path = Uri.UnescapeDataString(pathParts[0]);
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (pathParts.Length == 2)
        {
            foreach (string pair in pathParts[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = pair.Split('=', 2);
                query[Uri.UnescapeDataString(kv[0])] =
                    kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        if (headers.ContainsKey("Transfer-Encoding"))
            throw new ArgumentException("chunked requests are not supported");

        bool isUpload = method == "POST" &&
            path.StartsWith("/jobs/", StringComparison.Ordinal) &&
            path.EndsWith("/files", StringComparison.Ordinal);
        long maxBody = isUpload ? JobManager.MaxUploadBytes
            : method == "PUT" && path == "/files" ? FileService.MaxFileBytes
            : method == "PUT" && path == "/vault" ? VaultService.MaxVaultBytes
            : path == "/clipboard" ? 1048576
            : path is "/files/patch" or "/exec/batch" or "/ui/action" ? 1048576
            : path == "/e2e" ? 2097152
            : path == "/worker/ollama" ? 262144 : 65536;
        long contentLength = 0;
        if (headers.TryGetValue("Content-Length", out string lengthText))
        {
            if (!long.TryParse(lengthText, out contentLength) || contentLength < 0 || contentLength > maxBody)
                throw new ArgumentException("request body is too large");
        }

        // Do not read a large body from an unauthenticated caller.
        if (path != "/health" && !isAuthorized(headers))
            return new HttpRequest(method, path, headers, Array.Empty<byte>(), query, first[1]);

        using var bodyStream = new MemoryStream();
        byte[] already = buffer.Skip(headerEnd + 4).ToArray();
        bodyStream.Write(already, 0, (int)Math.Min(already.Length, contentLength));
        var readChunk = new byte[65536];
        while (bodyStream.Length < contentLength)
        {
            int read = await stream.ReadAsync(readChunk, 0,
                (int)Math.Min(readChunk.Length, contentLength - bodyStream.Length));
            if (read == 0) throw new ArgumentException("request body ended early");
            bodyStream.Write(readChunk, 0, read);
        }

        return new HttpRequest(method, path, headers, bodyStream.ToArray(), query, first[1]);
    }

    private static int IndexOfHeaderEnd(List<byte> buffer)
    {
        for (int i = 0; i + 3 < buffer.Count; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' &&
                buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private bool IsAuthorized(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Authorization", out string header))
            return false;
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        string supplied = header[prefix.Length..].Trim();
        byte[] suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(_config.Token));
        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    private async Task<int> Route(Stream stream, HttpRequest request, bool innerE2e = false)
    {
        if (request.Method == "GET" && request.Path == "/health")
        {
            await WriteJson(stream, 200, new { ok = true, service = "MuseLink", version = Program.Version });
            return 200;
        }

        if (!IsAuthorized(request))
        {
            await WriteJson(stream, 401, new { ok = false, error = "unauthorized" });
            return 401;
        }

        LastRequestAt = DateTimeOffset.Now;

        if (!innerE2e && _config.RequireSignedRequests && request.Path != "/security/register-key" &&
            !DeviceKeys.VerifySigned(_config, request.Method, request.RawPath ?? request.Path,
                request.Body, request.Headers, out string signError))
        {
            await WriteJson(stream, 401, new { ok = false, error = signError });
            return 401;
        }

        if (HomeNetwork.Paused(_config) && request.Path != "/status")
        {
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = "proximity gate: not on the home network, grants paused"
            });
            return 403;
        }

        if (request.Method == "POST" && request.Path == "/security/register-key")
        {
            using var doc = JsonDocument.Parse(
                request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
            string key = WishlistJson.Req(doc.RootElement, "publicKeySpkiBase64", 4096);
            using var probe = ECDsa.Create();
            probe.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            _config.MusePublicKey = key;
            _config.Save();
            AuditLog.Write("SECURITY muse signing key registered");
            await WriteJson(stream, 200, new
            {
                ok = true,
                fingerprint = DeviceKeys.Fingerprint(key),
                requireSignedRequests = _config.RequireSignedRequests
            });
            return 200;
        }

        if (request.Method == "GET" && request.Path == "/audit/verify")
        {
            await WriteJson(stream, 200, AuditLog.Verify());
            return 200;
        }

        if (request.Method == "GET" && request.Path == "/update/check")
        {
            try
            {
                await WriteJson(stream, 200, await UpdateService.CheckAsync(_config));
                return 200;
            }
            catch (Exception ex) when (ex is ArgumentException or HttpRequestException or JsonException)
            {
                await WriteJson(stream, 502, new { ok = false, error = ex.Message });
                return 502;
            }
        }

        if (request.Method == "POST" && request.Path == "/e2e")
        {
            using var doc = JsonDocument.Parse(
                request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
            var (innerMethod, innerPath, innerBody, key) = E2eService.Decrypt(doc.RootElement);
            string[] innerParts = innerPath.Split('?', 2);
            var innerQuery = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (innerParts.Length == 2)
                foreach (string pair in innerParts[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = pair.Split('=', 2);
                    innerQuery[Uri.UnescapeDataString(kv[0])] =
                        kv.Length == 2 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
                }
            var inner = new HttpRequest(innerMethod.ToUpperInvariant(),
                Uri.UnescapeDataString(innerParts[0]), request.Headers, innerBody, innerQuery);
            using var capture = new MemoryStream();
            if (inner.Path == "/e2e") throw new ArgumentException("nested /e2e is not allowed");
            int innerStatus = await Route(capture, inner, innerE2e: true);
            byte[] raw = capture.ToArray();
            int split = -1;
            for (int i = 0; i + 3 < raw.Length; i++)
                if (raw[i] == '\r' && raw[i + 1] == '\n' && raw[i + 2] == '\r' && raw[i + 3] == '\n')
                { split = i; break; }
            string head = split >= 0 ? Encoding.ASCII.GetString(raw[..split]) : "";
            string contentType = head.Split("\r\n")
                .FirstOrDefault(l => l.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))
                ?["Content-Type:".Length..].Trim() ?? "application/json";
            byte[] innerResponseBody = split >= 0 ? raw[(split + 4)..] : raw;
            await WriteJson(stream, 200,
                E2eService.EncryptResponse(key, innerStatus, contentType, innerResponseBody));
            return 200;
        }

        if (request.Method == "GET" && request.Path == "/status")
        {
            var bounds = ScreenCapture.VirtualScreen;
            await WriteJson(stream, 200, new
            {
                ok = true,
                service = "MuseLink",
                version = Program.Version,
                controlAllowed = _session.IsActive,
                sessionExpiresAt = _session.ExpiresAt?.ToString("o"),
                sessionUntimed = _session.Untimed,
                sessionMode = _session.Mode,
                trustedMode = _session.TrustedMode,
                bindAddress = _config.BindAddress,
                port = _config.Port,
                screen = new { left = bounds.Left, top = bounds.Top, width = bounds.Width, height = bounds.Height },
                coordinates = "normalized 0-1000 across the virtual screen",
                grants = _session.GrantsDto(),
                security = new
                {
                    requireSignedRequests = _config.RequireSignedRequests,
                    museKeyFingerprint = DeviceKeys.Fingerprint(_config.MusePublicKey),
                    devicePublicKey = DeviceKeys.DevicePublicKeyBase64,
                    deviceFingerprint = DeviceKeys.Fingerprint(DeviceKeys.DevicePublicKeyBase64),
                    sensitiveGate = _config.SensitiveGateEnabled,
                    proximityGate = _config.ProximityGateEnabled,
                    proximityPaused = HomeNetwork.Paused(_config),
                    homeNetworkSeen = HomeNetwork.HomeSeen(_config),
                    networkFingerprint = HomeNetwork.CurrentFingerprint()?[..16],
                    paused = _session.Paused
                },
                approvedRoots = _config.ApprovedRoots.Select(r => new { id = r.Id, path = r.Path, access = r.Access }).ToArray()
            });
            return 200;
        }

        if (request.Method == "GET" && request.Path == "/capabilities")
        {
            await WriteJson(stream, 200, Capabilities.Detect());
            return 200;
        }

        if (request.Path.StartsWith("/ui/", StringComparison.Ordinal) ||
            request.Path == "/windows/screenshot" || request.Path == "/events" ||
            request.Path == "/vault" || request.Path == "/vault/list" ||
            request.Path.StartsWith("/index/", StringComparison.Ordinal) ||
            request.Path.StartsWith("/shell/", StringComparison.Ordinal) ||
            request.Path == "/exec/batch" ||
            request.Path is "/files/search" or "/files/patch" or "/files/patch/undo")
            return await RouteWishlist(stream, request);

        if (request.Path == "/worker/ollama" || request.Path == "/worker/ollama/models")
            return await RouteWorker(stream, request);

        if (request.Path == "/windows" || request.Path == "/windows/foreground" ||
            request.Path == "/screen/changed")
            return await RouteEyes(stream, request);

        if (request.Path == "/files" || request.Path.StartsWith("/files/", StringComparison.Ordinal) ||
            request.Path == "/clipboard" || request.Path == "/exec")
            return await RouteDirect(stream, request);

        if (request.Path == "/jobs" || request.Path.StartsWith("/jobs/", StringComparison.Ordinal))
            return await RouteJobs(stream, request);

        bool isControlEndpoint =
            (request.Method == "GET" && request.Path == "/screen.png") ||
            (request.Method == "POST" && request.Path.StartsWith("/mouse/", StringComparison.Ordinal)) ||
            (request.Method == "POST" && request.Path.StartsWith("/keyboard/", StringComparison.Ordinal));

        if (!isControlEndpoint)
        {
            await WriteJson(stream, 404, new { ok = false, error = "not found" });
            return 404;
        }

        if (!_session.IsActive)
        {
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = "control session is not approved; allow control locally in MuseLink"
            });
            return 403;
        }

        var foregroundWindow = EyesService.Find(null, null);
        if (foregroundWindow != null &&
            SecurityService.IsBlocked(_config, foregroundWindow.Process, foregroundWindow.Title))
        {
            AuditLog.Write("REDACTION blocked foreground control refused");
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = "foreground app is on the banking/password blocklist; control refused"
            });
            return 403;
        }

        if (request.Method == "GET" && request.Path == "/screen.png")
        {
            var shot = CaptureService.Screen(request.Query);
            if (shot.Unchanged)
            {
                await WriteResponse(stream, 304, shot.ContentType, Array.Empty<byte>(),
                    new() { ["X-MuseLink-Hash"] = shot.Hash });
                return 304;
            }
            await WriteResponse(stream, 200, shot.ContentType, shot.Data,
                new() { ["X-MuseLink-Hash"] = shot.Hash });
            return 200;
        }

        using var document = JsonDocument.Parse(request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
        var root = document.RootElement;

        switch (request.Path)
        {
            case "/mouse/move":
            {
                int x = RequiredInt(root, "x", 0, 1000);
                int y = RequiredInt(root, "y", 0, 1000);
                InputController.MoveMouse(x, y);
                break;
            }
            case "/mouse/click":
            {
                if (root.TryGetProperty("x", out _) || root.TryGetProperty("y", out _))
                {
                    int x = RequiredInt(root, "x", 0, 1000);
                    int y = RequiredInt(root, "y", 0, 1000);
                    InputController.MoveMouse(x, y);
                }
                string button = OptionalString(root, "button", "left");
                bool doubleClick = OptionalBool(root, "double", false);
                InputController.Click(button, doubleClick);
                break;
            }
            case "/mouse/scroll":
            {
                int delta = RequiredInt(root, "delta", -2400, 2400);
                InputController.Scroll(delta);
                break;
            }
            case "/keyboard/text":
            {
                string text = RequiredString(root, "text", 2000);
                InputController.TypeText(text);
                break;
            }
            case "/keyboard/key":
            {
                string key = RequiredString(root, "key", 32);
                var modifiers = new List<string>();
                if (root.TryGetProperty("modifiers", out var mods))
                {
                    if (mods.ValueKind != JsonValueKind.Array || mods.GetArrayLength() > 4)
                        throw new ArgumentException("modifiers must be an array of up to 4 keys");
                    foreach (var item in mods.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                            throw new ArgumentException("modifiers must be strings");
                        modifiers.Add(item.GetString());
                    }
                }
                InputController.PressKey(key, modifiers);
                break;
            }
            default:
                await WriteJson(stream, 404, new { ok = false, error = "not found" });
                return 404;
        }

        await WriteJson(stream, 200, new { ok = true });
        return 200;
    }

    // Wishlist (0.7.0): UI automation, window screenshot, search/patch,
    // batch + persistent shell, event feed, vault + index. Each behind
    // its own grant (or the mapped existing grant), live in trusted mode.
    private async Task<int> RouteWishlist(Stream stream, HttpRequest request)
    {
        string Q(string name) => request.Query.TryGetValue(name, out string v) ? v : null;
        async Task<int> Deny(string grant)
        {
            await WriteJson(stream, 403, new { ok = false, error = $"{grant} grant is not approved; allow it locally in MuseLink or enable trusted mode" });
            return 403;
        }
        JsonDocument Body() => JsonDocument.Parse(
            request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));

        try
        {
            if (request.Path == "/ui/tree" && request.Method == "GET")
            {
                if (!_session.UiAllowed) return await Deny("UI automation");
                await WriteJson(stream, 200, UiService.Tree(_config, Q("pid"), Q("title"), Q("maxDepth"), Q("maxNodes")));
                return 200;
            }
            if (request.Path == "/ui/action" && request.Method == "POST")
            {
                if (!_session.UiAllowed) return await Deny("UI automation");
                using var doc = Body();
                await WriteJson(stream, 200, UiService.Action(_config, doc.RootElement));
                return 200;
            }
            if (request.Path == "/windows/screenshot" && request.Method == "GET")
            {
                if (!_session.EyesAllowed) return await Deny("eyeballs");
                var shot = CaptureService.Window(_config, request.Query);
                if (shot.Unchanged)
                {
                    await WriteResponse(stream, 304, shot.ContentType, Array.Empty<byte>(),
                        new() { ["X-MuseLink-Hash"] = shot.Hash });
                    return 304;
                }
                await WriteResponse(stream, 200, shot.ContentType, shot.Data,
                    new() { ["X-MuseLink-Hash"] = shot.Hash });
                return 200;
            }
            if (request.Path == "/files/search" && request.Method == "POST")
            {
                if (!_session.FilesAllowed) return await Deny("files");
                using var doc = Body();
                await WriteJson(stream, 200, SearchPatchService.Search(_config, doc.RootElement));
                return 200;
            }
            if (request.Path == "/files/patch" && request.Method == "POST")
            {
                if (!_session.FilesAllowed) return await Deny("files");
                using var doc = Body();
                await WriteJson(stream, 200, SearchPatchService.Patch(_config, doc.RootElement));
                return 200;
            }
            if (request.Path == "/files/patch/undo" && request.Method == "POST")
            {
                if (!_session.FilesAllowed) return await Deny("files");
                using var doc = Body();
                await WriteJson(stream, 200, SearchPatchService.Undo(_config, doc.RootElement));
                return 200;
            }
            if (request.Path == "/exec/batch" && request.Method == "POST")
            {
                if (!_session.ExecAllowed) return await Deny("command");
                using var doc = Body();
                await WriteJson(stream, 200, await BatchService.RunAsync(
                    _config, _exec, doc.RootElement, _session.ShellAllowed));
                return 200;
            }
            if (request.Path == "/shell/session" && request.Method == "POST")
            {
                if (!_session.ShellAllowed) return await Deny("shell");
                using var doc = Body();
                await WriteJson(stream, 201, _shellSessions.Create(_config, doc.RootElement));
                return 201;
            }
            if (request.Path == "/shell/session" && request.Method == "GET")
            {
                if (!_session.ShellAllowed) return await Deny("shell");
                await WriteJson(stream, 200, _shellSessions.List());
                return 200;
            }
            if (request.Path.StartsWith("/shell/session/", StringComparison.Ordinal) &&
                request.Method == "POST")
            {
                if (!_session.ShellAllowed) return await Deny("shell");
                string[] parts = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 4 && parts[3] == "run")
                {
                    using var doc = Body();
                    await WriteJson(stream, 200, await _shellSessions.RunAsync(parts[2], doc.RootElement));
                    return 200;
                }
                if (parts.Length == 4 && parts[3] == "close")
                {
                    await WriteJson(stream, 200, _shellSessions.Close(parts[2]));
                    return 200;
                }
            }
            if (request.Path == "/events" && request.Method == "GET")
            {
                if (!_session.EventsAllowed) return await Deny("event feed");
                await WriteJson(stream, 200, _events.Poll(Q("since"), Q("limit")));
                return 200;
            }
            if (request.Path == "/vault" && request.Method == "PUT")
            {
                if (!_session.VaultAllowed) return await Deny("memory vault");
                await WriteJson(stream, 200, VaultService.Put(Q("name"), request.Body));
                return 200;
            }
            if (request.Path == "/vault" && request.Method == "GET")
            {
                if (!_session.VaultAllowed) return await Deny("memory vault");
                byte[] data = VaultService.Get(Q("name"));
                await WriteResponse(stream, 200, "application/octet-stream", data);
                return 200;
            }
            if (request.Path == "/vault/list" && request.Method == "GET")
            {
                if (!_session.VaultAllowed) return await Deny("memory vault");
                await WriteJson(stream, 200, VaultService.List());
                return 200;
            }
            if (request.Path == "/index/build" && request.Method == "POST")
            {
                if (!_session.VaultAllowed) return await Deny("memory vault/index");
                using var doc = Body();
                await WriteJson(stream, 200, IndexService.Build(_config, doc.RootElement));
                return 200;
            }
            if (request.Path == "/index/search" && request.Method == "GET")
            {
                if (!_session.VaultAllowed) return await Deny("memory vault/index");
                await WriteJson(stream, 200, IndexService.Search(Q("root"), Q("q")));
                return 200;
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            await WriteJson(stream, 403, new { ok = false, error = ex.Message });
            return 403;
        }
        await WriteJson(stream, 404, new { ok = false, error = "not found" });
        return 404;
    }

    private async Task<int> RouteEyes(Stream stream, HttpRequest request)
    {
        // Eyeballs (0.6.0): own grant tier, live in trusted mode.
        // Metadata and hashes only; no window contents, no images.
        if (!_session.EyesAllowed)
        {
            await WriteJson(stream, 403, new { ok = false, error = "eyeballs grant is not approved; allow it locally in MuseLink or enable trusted mode" });
            return 403;
        }
        if (request.Method == "GET" && request.Path == "/windows")
        {
            await WriteJson(stream, 200, EyesService.Windows());
            return 200;
        }
        if (request.Method == "GET" && request.Path == "/windows/foreground")
        {
            await WriteJson(stream, 200, EyesService.Foreground());
            return 200;
        }
        if (request.Method == "GET" && request.Path == "/screen/changed")
        {
            string since = request.Query.TryGetValue("since", out string v) ? v : null;
            await WriteJson(stream, 200, EyesService.ScreenChanged(since));
            return 200;
        }
        await WriteJson(stream, 404, new { ok = false, error = "not found" });
        return 404;
    }

    private async Task<int> RouteDirect(Stream stream, HttpRequest request)
    {
        // Direct powers (0.5.0): each its own grant tier, live in
        // trusted mode. Files/exec are scoped to approved roots.
        string Q(string name) => request.Query.TryGetValue(name, out string v) ? v : null;

        if (request.Path.StartsWith("/files", StringComparison.Ordinal))
        {
            if (!_session.FilesAllowed)
            {
                await WriteJson(stream, 403, new { ok = false, error = "files grant is not approved; allow it locally in MuseLink or enable trusted mode" });
                return 403;
            }
            if (request.Method == "GET" && request.Path == "/files/roots")
            {
                await WriteJson(stream, 200, FileService.Roots(_config));
                return 200;
            }
            if (request.Method == "GET" && request.Path == "/files/list")
            {
                await WriteJson(stream, 200, FileService.List(_config, Q("root"), Q("path") ?? ""));
                return 200;
            }
            if (request.Method == "GET" && request.Path == "/files")
            {
                byte[] data = FileService.Read(_config, Q("root"), Q("path") ?? "");
                await WriteResponse(stream, 200, "application/octet-stream", data);
                return 200;
            }
            if (request.Method == "PUT" && request.Path == "/files")
            {
                await WriteJson(stream, 200, FileService.Write(_config, Q("root"), Q("path") ?? "", request.Body));
                return 200;
            }
        }
        else if (request.Path == "/clipboard")
        {
            if (!_session.ClipboardAllowed)
            {
                await WriteJson(stream, 403, new { ok = false, error = "clipboard grant is not approved; allow it locally in MuseLink or enable trusted mode" });
                return 403;
            }
            if (request.Method == "GET")
            {
                await WriteJson(stream, 200, ClipboardService.Get());
                return 200;
            }
            if (request.Method == "POST")
            {
                using var document = JsonDocument.Parse(
                    request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
                await WriteJson(stream, 200, ClipboardService.Set(document.RootElement));
                return 200;
            }
        }
        else if (request.Path == "/exec" && request.Method == "POST")
        {
            if (!_session.ExecAllowed)
            {
                await WriteJson(stream, 403, new { ok = false, error = "command grant is not approved; allow it locally in MuseLink or enable trusted mode" });
                return 403;
            }
            using var document = JsonDocument.Parse(
                request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
            try
            {
                string programText = WishlistJson.Str(document.RootElement, "program", 512) ?? "";
                string commandText = WishlistJson.Str(document.RootElement, "command", 8192) ?? "";
                if (SecurityService.IsBlocked(_config, programText, ""))
                    throw new UnauthorizedAccessException("program is on the banking/password blocklist");
                SecurityService.GateText(_config, commandText + " " + programText, "command");
                await WriteJson(stream, 200,
                    await _exec.RunAsync(_config, document.RootElement, _session.ShellAllowed));
                return 200;
            }
            catch (UnauthorizedAccessException ex)
            {
                await WriteJson(stream, 403, new { ok = false, error = ex.Message });
                return 403;
            }
        }

        await WriteJson(stream, 404, new { ok = false, error = "not found" });
        return 404;
    }

    private async Task<int> RouteWorker(Stream stream, HttpRequest request)
    {
        // Local-worker module: own grant tier, live in trusted mode.
        if (!_session.WorkerAllowed)
        {
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = "local worker grant is not approved; allow it locally in MuseLink or enable trusted mode"
            });
            return 403;
        }

        if (request.Method == "GET" && request.Path == "/worker/ollama/models")
        {
            await WriteJson(stream, 200, await _worker.ModelsAsync());
            return 200;
        }

        if (request.Method == "POST" && request.Path == "/worker/ollama")
        {
            using var document = JsonDocument.Parse(
                request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
            try
            {
                await WriteJson(stream, 200, await _worker.GenerateAsync(document.RootElement));
                return 200;
            }
            catch (InvalidOperationException ex)
            {
                await WriteJson(stream, 502, new { ok = false, error = ex.Message });
                return 502;
            }
        }

        await WriteJson(stream, 404, new { ok = false, error = "not found" });
        return 404;
    }

    private bool GrantForJobType(string type) => type switch
    {
        "download" => _session.DownloadAllowed,
        "run" => _session.RunAllowed,
        _ => _session.BuildAllowed
    };

    private async Task<int> RouteJobs(Stream stream, HttpRequest request)
    {
        // Grant per job type: build types need the build grant, download
        // needs the download grant, run needs the run grant. Trusted mode
        // makes all of them live while the paired token is active.
        string[] parts = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        string requiredType = null;
        if (parts.Length == 1 && request.Method == "POST")
        {
            try
            {
                using var peek = JsonDocument.Parse(
                    request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
                if (peek.RootElement.TryGetProperty("type", out var t) &&
                    t.ValueKind == JsonValueKind.String)
                    requiredType = t.GetString();
            }
            catch { }
        }
        else if (parts.Length >= 2)
        {
            requiredType = _jobs.Get(parts[1])?.Type;
        }

        if (requiredType != null && !GrantForJobType(requiredType))
        {
            string grant = requiredType switch
            {
                "download" => "download",
                "run" => "run",
                _ => "build"
            };
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = $"{grant} grant is not approved; allow it locally in MuseLink or enable trusted mode"
            });
            return 403;
        }
        if (requiredType == null && parts.Length == 1 && !_session.BuildAllowed &&
            !_session.DownloadAllowed && !_session.RunAllowed)
        {
            await WriteJson(stream, 403, new
            {
                ok = false,
                error = "no job grant is approved; allow jobs locally in MuseLink or enable trusted mode"
            });
            return 403;
        }

        // parts: ["jobs"] or ["jobs", id] or ["jobs", id, action] or
        // ["jobs", id, "artifacts", name...]
        if (parts.Length == 1 && request.Method == "POST")
        {
            using var document = JsonDocument.Parse(
                request.Body.Length == 0 ? "{}" : Encoding.UTF8.GetString(request.Body));
            if (requiredType == "download")
                SecurityService.Gate(_config, "install", "download job");
            if (requiredType == "run")
                SecurityService.Gate(_config, "install", "run job");
            var job = _jobs.Create(document.RootElement);
            await WriteJson(stream, 201, job.ToDto());
            return 201;
        }

        if (parts.Length >= 2)
        {
            var job = _jobs.Get(parts[1]);
            if (job == null)
            {
                await WriteJson(stream, 404, new { ok = false, error = "job not found" });
                return 404;
            }

            if (parts.Length == 2 && request.Method == "GET")
            {
                await WriteJson(stream, 200, job.ToDto());
                return 200;
            }
            if (parts.Length == 3 && parts[2] == "start" && request.Method == "POST")
            {
                await WriteJson(stream, 200, _jobs.Start(job).ToDto());
                return 200;
            }
            if (parts.Length == 3 && parts[2] == "cancel" && request.Method == "POST")
            {
                await WriteJson(stream, 200, _jobs.Cancel(job, "api-cancel").ToDto());
                return 200;
            }
            if (parts.Length == 3 && parts[2] == "files" && request.Method == "POST")
            {
                // X-MuseLink-Filename is the current header; the old
            // X-Janus-Filename is still accepted for compatibility.
            if ((!request.Headers.TryGetValue("X-MuseLink-Filename", out string fileName) &&
                 !request.Headers.TryGetValue("X-Janus-Filename", out fileName)) ||
                    string.IsNullOrWhiteSpace(fileName))
                    throw new ArgumentException("X-MuseLink-Filename header is required");
                _jobs.Upload(job, Uri.UnescapeDataString(fileName.Trim()), request.Body);
                await WriteJson(stream, 200, job.ToDto());
                return 200;
            }
            if (parts.Length >= 4 && parts[2] == "artifacts" && request.Method == "GET")
            {
                string name = string.Join("/", parts.Skip(3));
                byte[] data = _jobs.ReadArtifact(job, name);
                if (data == null)
                {
                    await WriteJson(stream, 404, new { ok = false, error = "artifact not found" });
                    return 404;
                }
                AuditLog.Write($"JOB artifact-download id={job.Id} bytes={data.Length}");
                await WriteResponse(stream, 200, "application/octet-stream", data);
                return 200;
            }
        }

        await WriteJson(stream, 404, new { ok = false, error = "not found" });
        return 404;
    }

    private static int RequiredInt(JsonElement root, string name, int min, int max)
    {
        if (!root.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int result) || result < min || result > max)
            throw new ArgumentException($"{name} must be an integer from {min} to {max}");
        return result;
    }

    private static string RequiredString(JsonElement root, string name, int maxLength)
    {
        if (!root.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"{name} must be a string");
        string result = value.GetString() ?? "";
        if (result.Length > maxLength)
            throw new ArgumentException($"{name} is too long");
        return result;
    }

    private static string OptionalString(JsonElement root, string name, string fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;

    private static bool OptionalBool(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
            ? value.GetBoolean()
            : fallback;

    private static async Task WriteJson(Stream stream, int status, object payload)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload);
        await WriteResponse(stream, status, "application/json; charset=utf-8", body);
    }

    private static async Task WriteResponse(Stream stream, int status, string contentType, byte[] body, Dictionary<string,string> extraHeaders = null)
    {
        string reason = status switch
        {
            200 => "OK", 201 => "Created", 400 => "Bad Request", 401 => "Unauthorized",
            304 => "Not Modified",
            403 => "Forbidden", 404 => "Not Found", 429 => "Too Many Requests",
            502 => "Bad Gateway",
            503 => "Service Unavailable", _ => "Internal Server Error"
        };
        string headers =
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n" +
            (extraHeaders == null ? "" : string.Concat(extraHeaders.Select(h => $"{h.Key}: {h.Value}\r\n"))) +
            "\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
        await stream.WriteAsync(body, 0, body.Length);
        await stream.FlushAsync();
    }
}

internal sealed class MainForm : Form
{
    private const int HotkeyId = 0x4D43; // "MC"
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkQ = 0x51;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private readonly AppConfig _config = AppConfig.LoadOrCreate();
    private readonly SessionManager _session = new();
    private readonly ControlServer _server;
    private readonly NotifyIcon _tray;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Label _statusLabel = new();
    private readonly Label _warningLabel = new();
    private readonly TextBox _bindBox = new();
    private readonly NumericUpDown _portBox = new();
    private readonly TextBox _tokenBox = new();
    private readonly CheckBox _showToken = new();
    private readonly CheckBox _rotateOnStartup = new();
    private readonly CheckBox _grantScreenInput = new();
    private readonly CheckBox _grantBuild = new();
    private readonly CheckBox _grantDownload = new();
    private readonly CheckBox _grantRun = new();
    private readonly CheckBox _grantWorker = new();
    private readonly CheckBox _grantFiles = new();
    private readonly CheckBox _grantClipboard = new();
    private readonly CheckBox _grantExec = new();
    private readonly CheckBox _grantShell = new();
    private readonly CheckBox _grantEyes = new();
    private readonly CheckBox _grantUi = new();
    private readonly CheckBox _grantEvents = new();
    private readonly CheckBox _grantVault = new();
    private readonly Label _activeLabel = new();
    private readonly CheckBox _requireSigned = new();
    private readonly CheckBox _sensitiveGate = new();
    private readonly CheckBox _proximityGate = new();
    private readonly TextBox _blockedProcessesBox = new();
    private readonly TextBox _blockedTitlesBox = new();
    private readonly TextBox _updateUrlBox = new();
    private readonly Label _fingerprintLabel = new();
    private readonly ListBox _rootsBox = new();
    private readonly CheckBox _trustedMode = new();
    private readonly CheckBox _tunnelEnabled = new();
    private readonly TextBox _relayBox = new();
    private readonly TunnelClient _tunnel;
    private ToolStripMenuItem _trustedMenuItem;
    private bool _syncingTrusted;
    private bool _reallyExit;
    private bool _wasActive;

    public MainForm()
    {
        _server = new ControlServer(_config, _session);
        _tunnel = new TunnelClient(() => _config);

        Text = "MuseLink — Windows Companion Prototype (Project Janus)";
        Icon = LoadAppIcon();
        Width = 760;
        Height = 1120;
        MinimumSize = new Size(680, 1040);
        StartPosition = FormStartPosition.CenterScreen;

        var title = new Label
        {
            Text = "MuseLink",
            Font = new Font(Font.FontFamily, 22, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(24, 18)
        };
        var subtitle = new Label
        {
            Text = "Muse Windows Companion Prototype — control is OFF until you allow a session.",
            AutoSize = true,
            Location = new Point(26, 62)
        };

        _statusLabel.Location = new Point(26, 96);
        _statusLabel.Size = new Size(690, 54);
        _statusLabel.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);

        _grantScreenInput.Text = "Screen + input";
        _grantScreenInput.Location = new Point(26, 158);
        _grantScreenInput.AutoSize = true;
        _grantBuild.Text = "Build / test / render jobs";
        _grantBuild.Location = new Point(170, 158);
        _grantBuild.AutoSize = true;
        _grantDownload.Text = "Download jobs";
        _grantDownload.Location = new Point(380, 158);
        _grantDownload.AutoSize = true;
        _grantRun.Text = "Run built apps";
        _grantRun.Location = new Point(520, 158);
        _grantRun.AutoSize = true;
        _grantWorker.Text = "Local worker (Ollama)";
        _grantWorker.Location = new Point(26, 182);
        _grantWorker.AutoSize = true;

        _grantFiles.Text = "Files (approved folders)";
        _grantFiles.Location = new Point(26, 206);
        _grantFiles.AutoSize = true;
        _grantClipboard.Text = "Clipboard";
        _grantClipboard.Location = new Point(220, 206);
        _grantClipboard.AutoSize = true;
        _grantExec.Text = "Commands";
        _grantExec.Location = new Point(330, 206);
        _grantExec.AutoSize = true;
        _grantShell.Text = "Shell commands";
        _grantShell.Location = new Point(430, 206);
        _grantShell.AutoSize = true;
        _grantEyes.Text = "Eyeballs (windows)";
        _grantEyes.Location = new Point(570, 206);
        _grantEyes.AutoSize = true;

        _grantUi.Text = "UI automation";
        _grantUi.Location = new Point(26, 230);
        _grantUi.AutoSize = true;
        _grantEvents.Text = "Event feed";
        _grantEvents.Location = new Point(170, 230);
        _grantEvents.AutoSize = true;
        _grantVault.Text = "Memory vault + index";
        _grantVault.Location = new Point(290, 230);
        _grantVault.AutoSize = true;

        _trustedMode.Text = "Trust your Muse while token is active (all grants live; rotation/kill switch turns it off)";
        _trustedMode.Location = new Point(220, 182);
        _trustedMode.AutoSize = true;
        _trustedMode.Font = new Font(Font.FontFamily, 10, FontStyle.Bold);
        _trustedMode.Checked = _config.TrustedMode;
        if (_config.TrustedMode) _session.SetTrusted(true, "startup-config");
        _trustedMode.CheckedChanged += (_, _) =>
        {
            if (_syncingTrusted) return;
            SetTrustedMode(_trustedMode.Checked, "local-checkbox");
        };

        var allowButton = MakeButton("Allow selected for 30 minutes", 26, 262, 250);
        allowButton.Click += (_, _) => AllowControl(untimed: false);
        var allowUntimedButton = MakeButton("Allow selected until I stop it", 290, 262, 250);
        allowUntimedButton.Click += (_, _) => AllowControl(untimed: true);
        var stopButton = MakeButton("Stop all now", 554, 262, 150);
        stopButton.Click += (_, _) => StopControl("local-button");
        var aboutButton = MakeButton("About / credits", 26, 306, 170);
        aboutButton.Click += (_, _) => ShowAbout();

        var bindLabel = MakeLabel("Bind address (127.0.0.1 is safest):", 26, 334);
        _bindBox.Location = new Point(26, 360);
        _bindBox.Width = 220;
        _bindBox.Text = _config.BindAddress;

        var portLabel = MakeLabel("Port:", 270, 334);
        _portBox.Location = new Point(270, 360);
        _portBox.Width = 110;
        _portBox.Minimum = 1024;
        _portBox.Maximum = 65535;
        _portBox.Value = _config.Port;

        var restartButton = MakeButton("Save && restart server", 404, 356, 220);
        restartButton.Click += (_, _) => SaveAndRestartServer();

        _warningLabel.Location = new Point(26, 398);
        _warningLabel.Size = new Size(690, 42);
        _warningLabel.ForeColor = Color.DarkRed;

        var tokenLabel = MakeLabel("Bearer token (keep private; do not paste it into chat):", 26, 448);
        _tokenBox.Location = new Point(26, 474);
        _tokenBox.Width = 500;
        _tokenBox.ReadOnly = true;
        _tokenBox.Text = _config.Token;
        _tokenBox.UseSystemPasswordChar = true;

        _showToken.Text = "Show";
        _showToken.Location = new Point(540, 476);
        _showToken.AutoSize = true;
        _showToken.CheckedChanged += (_, _) =>
            _tokenBox.UseSystemPasswordChar = !_showToken.Checked;

        var copyButton = MakeButton("Copy token", 26, 514, 140);
        copyButton.Click += (_, _) =>
        {
            Clipboard.SetText(_config.Token);
            _tray.ShowBalloonTip(2500, Program.AppName, "Token copied. Treat it like a password.", ToolTipIcon.Warning);
        };

        var rotateButton = MakeButton("Rotate token", 180, 514, 180);
        rotateButton.Click += (_, _) => RotateToken();

        var logButton = MakeButton("Open log folder", 374, 514, 170);
        logButton.Click += (_, _) =>
            Process.Start(new ProcessStartInfo("explorer.exe", AppConfig.DataDirectory) { UseShellExecute = true });

        _rotateOnStartup.Text = "Rotate token on startup (re-pair your Muse after each restart)";
        _rotateOnStartup.Location = new Point(26, 560);
        _rotateOnStartup.AutoSize = true;
        _rotateOnStartup.Checked = _config.RotateTokenOnStartup;
        _rotateOnStartup.CheckedChanged += (_, _) =>
        {
            _config.RotateTokenOnStartup = _rotateOnStartup.Checked;
            _config.Save();
            AuditLog.Write(
                $"TOKEN rotate-on-startup {(_rotateOnStartup.Checked ? "enabled" : "disabled")}");
        };

        var rootsLabel = MakeLabel(
            "Approved folders for files/commands (none by default; double-click toggles read-only):", 26, 592);
        _rootsBox.Location = new Point(26, 618);
        _rootsBox.Size = new Size(500, 74);
        RefreshRootsBox();
        var addRootButton = MakeButton("Add folder...", 540, 618, 160);
        addRootButton.Click += (_, _) => AddApprovedRoot();
        _rootsBox.DoubleClick += (_, _) =>
        {
            int index = _rootsBox.SelectedIndex;
            if (index < 0 || index >= _config.ApprovedRoots.Count) return;
            var root = _config.ApprovedRoots[index];
            root.Access = root.ReadOnly ? "readwrite" : "readonly";
            _config.Save();
            AuditLog.Write($"ROOTS access id={root.Id} access={root.Access}");
            RefreshRootsBox();
        };
        var removeRootButton = MakeButton("Remove selected", 540, 658, 160);
        removeRootButton.Click += (_, _) => RemoveApprovedRoot();

        var relayLabel = MakeLabel(
            $"MuseLink relay (optional own tunnel) — device id: {_config.DeviceId}", 26, 712);
        _relayBox.Location = new Point(26, 738);
        _relayBox.Width = 420;
        _relayBox.Text = _config.RelayUrl;
        _relayBox.PlaceholderText = "wss://relay.example.com";
        _tunnelEnabled.Text = "Connect through MuseLink relay";
        _tunnelEnabled.Location = new Point(460, 740);
        _tunnelEnabled.AutoSize = true;
        _tunnelEnabled.Checked = _config.TunnelEnabled;
        _tunnelEnabled.CheckedChanged += (_, _) =>
        {
            _config.RelayUrl = _relayBox.Text.Trim();
            _config.TunnelEnabled = _tunnelEnabled.Checked;
            _config.Save();
            AuditLog.Write($"TUNNEL {(_tunnelEnabled.Checked ? "enabled" : "disabled")} by=local-checkbox");
            if (_tunnelEnabled.Checked) _tunnel.Start(); else _tunnel.Stop();
            RefreshStatus();
        };

        var safety = new Label
        {
            Text =
                "Safety: every grant is off by default and resets when MuseLink restarts, including " +
                "untimed approval. Screen/input, build, download, run and local worker are separate grants, allowed for " +
                "30 minutes or until you stop them. Kill switch: Ctrl+Alt+Shift+Q stops grants, commands " +
                "and jobs. The token rotates on startup (unless unticked above), so your Muse " +
                "must be re-paired through the secure page after each restart; never paste " +
                "the token into chat. Files/commands only inside approved folders; shell is a separate grant. No auto-start, jobs run in " +
                "%APPDATA%\\MuseLink\\jobs sandbox.",
            Location = new Point(26, 782),
            Size = new Size(690, 72)
        };

        var credit = new Label
        {
            Text = Program.CreditLine,
            Location = new Point(26, 1024),
            Size = new Size(690, 48),
            ForeColor = Color.DimGray
        };

        _activeLabel.Location = new Point(220, 314);
        _activeLabel.AutoSize = true;
        _activeLabel.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
        _activeLabel.Text = "○ Muse idle";
        var pauseButton = MakeButton("Pause / resume Muse", 430, 306, 200);
        pauseButton.Click += (_, _) =>
        {
            _session.SetPaused(!_session.Paused, "local-button");
            RefreshStatus();
        };

        _requireSigned.Text = "Require signed requests";
        _requireSigned.Location = new Point(26, 862);
        _requireSigned.AutoSize = true;
        _requireSigned.Checked = _config.RequireSignedRequests;
        _requireSigned.CheckedChanged += (_, _) =>
        {
            _config.RequireSignedRequests = _requireSigned.Checked;
            _config.Save();
            AuditLog.Write($"SECURITY require-signed {(_requireSigned.Checked ? "on" : "off")}");
        };
        _sensitiveGate.Text = "Sensitive-action gate (buy/send/delete/install)";
        _sensitiveGate.Location = new Point(230, 862);
        _sensitiveGate.AutoSize = true;
        _sensitiveGate.Checked = _config.SensitiveGateEnabled;
        _sensitiveGate.CheckedChanged += (_, _) =>
        {
            _config.SensitiveGateEnabled = _sensitiveGate.Checked;
            _config.Save();
        };
        _proximityGate.Text = "Home-network proximity gate";
        _proximityGate.Location = new Point(560, 862);
        _proximityGate.AutoSize = true;
        _proximityGate.Checked = _config.ProximityGateEnabled;
        _proximityGate.CheckedChanged += (_, _) =>
        {
            _config.ProximityGateEnabled = _proximityGate.Checked;
            _config.Save();
            if (_proximityGate.Checked) HomeNetwork.LearnIfNeeded(_config);
        };
        var blockedLabel = MakeLabel(
            "Blocked processes / titles (comma lists; banking/password defaults always on):", 140, 892);
        _blockedProcessesBox.Location = new Point(26, 918);
        _blockedProcessesBox.Width = 340;
        _blockedProcessesBox.Text = string.Join(", ", _config.BlockedProcesses);
        _blockedProcessesBox.PlaceholderText = "extra blocked processes";
        _blockedTitlesBox.Location = new Point(380, 918);
        _blockedTitlesBox.Width = 340;
        _blockedTitlesBox.Text = string.Join(", ", _config.BlockedTitles);
        _blockedTitlesBox.PlaceholderText = "extra blocked / private titles";
        var saveBlockedButton = MakeButton("Save blocklists", 26, 948, 160);
        saveBlockedButton.Click += (_, _) =>
        {
            _config.BlockedProcesses = SplitList(_blockedProcessesBox.Text);
            _config.BlockedTitles = SplitList(_blockedTitlesBox.Text);
            _config.Save();
            AuditLog.Write("SECURITY blocklists updated");
        };
        _updateUrlBox.Location = new Point(200, 952);
        _updateUrlBox.Width = 340;
        _updateUrlBox.Text = _config.UpdateManifestUrl;
        _updateUrlBox.PlaceholderText = "https update manifest URL (optional)";
        var saveUpdateButton = MakeButton("Save update URL", 554, 948, 170);
        saveUpdateButton.Click += (_, _) =>
        {
            _config.UpdateManifestUrl = _updateUrlBox.Text.Trim();
            _config.Save();
        };
        _fingerprintLabel.Location = new Point(26, 990);
        _fingerprintLabel.AutoSize = true;
        _fingerprintLabel.Text =
            $"Device key fingerprint: {DeviceKeys.Fingerprint(DeviceKeys.DevicePublicKeyBase64)}   " +
            $"Muse key: {DeviceKeys.Fingerprint(_config.MusePublicKey) ?? "(none registered)"}";

        SecurityService.ConfirmLocally = prompt =>
        {
            bool approved = false;
            using var done = new ManualResetEventSlim(false);
            BeginInvoke(() =>
            {
                using var dialog = new Form
                {
                    Text = "MuseLink sensitive action",
                    Width = 460, Height = 220,
                    StartPosition = FormStartPosition.CenterScreen,
                    TopMost = true
                };
                var label = new Label
                {
                    Text = prompt + "\n\nNo answer in 30 seconds = denied.",
                    Location = new Point(16, 16), Size = new Size(420, 100)
                };
                var yes = new Button { Text = "Allow once", Location = new Point(220, 140), Width = 100 };
                var no = new Button { Text = "Deny", Location = new Point(330, 140), Width = 80 };
                yes.Click += (_, _) => { approved = true; dialog.Close(); };
                no.Click += (_, _) => dialog.Close();
                using var timer = new System.Windows.Forms.Timer { Interval = 30000 };
                timer.Tick += (_, _) => dialog.Close();
                timer.Start();
                dialog.Controls.AddRange(new Control[] { label, yes, no });
                dialog.ShowDialog(this);
                done.Set();
            });
            done.Wait(TimeSpan.FromSeconds(35));
            return approved;
        };

        Controls.AddRange(new Control[]
        {
            title, subtitle, _statusLabel, _grantScreenInput, _grantBuild, _grantDownload, _grantRun, _grantWorker, _trustedMode,
            allowButton, allowUntimedButton, stopButton, aboutButton,
            _grantFiles, _grantClipboard, _grantExec, _grantShell, _grantEyes, _grantUi, _grantEvents, _grantVault,
            rootsLabel, _rootsBox, addRootButton, removeRootButton,
            bindLabel, _bindBox, portLabel, _portBox, restartButton, _warningLabel,
            tokenLabel, _tokenBox, _showToken, copyButton, rotateButton, _rotateOnStartup,
            logButton, relayLabel, _relayBox, _tunnelEnabled, safety, credit,
            _activeLabel, pauseButton, _requireSigned, _sensitiveGate, _proximityGate,
            blockedLabel, _blockedProcessesBox, _blockedTitlesBox,
            saveBlockedButton, _updateUrlBox, saveUpdateButton, _fingerprintLabel
        });

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show MuseLink", null, (_, _) => ShowWindow());
        menu.Items.Add("Allow selected grants for 30 minutes", null, (_, _) => AllowControl(untimed: false));
        menu.Items.Add("Allow selected grants until I stop it", null, (_, _) => AllowControl(untimed: true));
        menu.Items.Add("Stop all now", null, (_, _) => StopControl("tray-menu"));
        menu.Items.Add("Pause / resume Muse", null, (_, _) =>
        {
            _session.SetPaused(!_session.Paused, "tray-menu");
            RefreshStatus();
        });
        _trustedMenuItem = new ToolStripMenuItem("Trust your Muse while token is active")
        {
            CheckOnClick = true,
            Checked = _config.TrustedMode
        };
        _trustedMenuItem.CheckedChanged += (_, _) =>
        {
            if (_syncingTrusted) return;
            SetTrustedMode(_trustedMenuItem.Checked, "tray-menu");
        };
        menu.Items.Add(_trustedMenuItem);
        menu.Items.Add("Rotate token", null, (_, _) => RotateToken());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("About / credits", null, (_, _) => ShowAbout());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());

        _tray = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "MuseLink — control OFF",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => ShowWindow();

        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        Load += (_, _) =>
        {
            RegisterHotKey(Handle, HotkeyId, ModControl | ModAlt | ModShift, VkQ);
            StartServer();
            if (_config.TunnelEnabled) _tunnel.Start();
            RefreshStatus();
            AuditLog.Write($"APP started trusted={_config.TrustedMode}");
        };

        FormClosing += (_, e) =>
        {
            if (_reallyExit) return;
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(2500, Program.AppName,
                "Still running in the tray. Use Exit there to close it fully.", ToolTipIcon.Info);
        };
    }

    private static List<string> SplitList(string text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x.Length > 0).Take(100).ToList();

    private static Button MakeButton(string text, int x, int y, int width) => new()
    {
        Text = text,
        Location = new Point(x, y),
        Width = width,
        Height = 36
    };

    private static Label MakeLabel(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        AutoSize = true
    };

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == HotkeyId)
        {
            StopControl("kill-switch-hotkey");
            _tray.ShowBalloonTip(3000, Program.AppName,
                "Kill switch pressed. Control is OFF.", ToolTipIcon.Warning);
        }
        base.WndProc(ref message);
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void AllowControl(bool untimed)
    {
        if (!_grantScreenInput.Checked && !_grantBuild.Checked &&
            !_grantDownload.Checked && !_grantRun.Checked && !_grantWorker.Checked &&
            !_grantFiles.Checked && !_grantClipboard.Checked &&
            !_grantExec.Checked && !_grantShell.Checked && !_grantEyes.Checked &&
            !_grantUi.Checked && !_grantEvents.Checked && !_grantVault.Checked)
        {
            MessageBox.Show("Tick at least one grant first, or enable trusted mode.",
                Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (untimed)
        {
            _session.AllowUntimed(
                _grantScreenInput.Checked, _grantBuild.Checked,
                _grantDownload.Checked, _grantRun.Checked, _grantWorker.Checked,
                _grantFiles.Checked, _grantClipboard.Checked,
                _grantExec.Checked, _grantShell.Checked, _grantEyes.Checked,
                _grantUi.Checked, _grantEvents.Checked, _grantVault.Checked);
        }
        else
        {
            _session.Allow(TimeSpan.FromMinutes(30),
                _grantScreenInput.Checked, _grantBuild.Checked,
                _grantDownload.Checked, _grantRun.Checked, _grantWorker.Checked,
                _grantFiles.Checked, _grantClipboard.Checked,
                _grantExec.Checked, _grantShell.Checked, _grantEyes.Checked,
                _grantUi.Checked, _grantEvents.Checked, _grantVault.Checked);
        }
        RefreshStatus();
        _tray.ShowBalloonTip(3000, Program.AppName,
            untimed
                ? "Selected grants allowed until you stop them. They reset when MuseLink restarts. Ctrl+Alt+Shift+Q stops everything, including jobs."
                : "Selected grants allowed for 30 minutes. Ctrl+Alt+Shift+Q stops everything, including jobs.",
            ToolTipIcon.Warning);
    }

    private void RefreshRootsBox()
    {
        _rootsBox.Items.Clear();
        foreach (var root in _config.ApprovedRoots)
            _rootsBox.Items.Add($"{root.Id}  —  {root.Path}{(root.ReadOnly ? "  [read-only]" : "")}");
        if (_rootsBox.Items.Count == 0)
            _rootsBox.Items.Add("(none approved)");
    }

    private void AddApprovedRoot()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Approve a folder for your Muse file/command access",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        string path = Path.GetFullPath(dialog.SelectedPath);
        if (_config.ApprovedRoots.Any(r =>
                string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase)))
            return;
        string id = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))
            .ToLowerInvariant().Replace(' ', '-');
        if (string.IsNullOrWhiteSpace(id)) id = "root";
        string baseId = id;
        int suffix = 2;
        while (_config.ApprovedRoots.Any(r => r.Id == id)) id = $"{baseId}-{suffix++}";
        _config.ApprovedRoots.Add(new ApprovedRoot { Id = id, Path = path });
        _config.Save();
        AuditLog.Write($"ROOTS added id={id}");
        RefreshRootsBox();
    }

    private void RemoveApprovedRoot()
    {
        int index = _rootsBox.SelectedIndex;
        if (index < 0 || index >= _config.ApprovedRoots.Count) return;
        string id = _config.ApprovedRoots[index].Id;
        _config.ApprovedRoots.RemoveAt(index);
        _config.Save();
        AuditLog.Write($"ROOTS removed id={id}");
        RefreshRootsBox();
    }

    private void SetTrustedMode(bool enabled, string reason)
    {
        _config.TrustedMode = enabled;
        _config.Save();
        if (enabled) _session.SetTrusted(true, reason);
        else _session.Stop(reason);
        SyncTrustedUi();
        RefreshStatus();
        _tray.ShowBalloonTip(3000, Program.AppName,
            enabled
                ? "Trusted mode ON: all grants live while the paired token is active. Ctrl+Alt+Shift+Q stops everything."
                : "Trusted mode OFF. All grants stopped.",
            ToolTipIcon.Warning);
    }

    private void SyncTrustedUi()
    {
        _syncingTrusted = true;
        try
        {
            _trustedMode.Checked = _session.TrustedMode;
            if (_trustedMenuItem != null) _trustedMenuItem.Checked = _session.TrustedMode;
        }
        finally { _syncingTrusted = false; }
    }

    private void StopControl(string reason, bool disableTrusted = true)
    {
        _session.Stop(reason, disableTrusted);
        if (disableTrusted && _config.TrustedMode)
        {
            _config.TrustedMode = false;
            _config.Save();
        }
        SyncTrustedUi();
        RefreshStatus();
    }

    // MuseLink icon (0.6.1, Ivan's pick #2: interlocking link/key),
    // embedded from assets/muselink.ico; also the exe ApplicationIcon.
    private static Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(MainForm).Assembly
                .GetManifestResourceStream("muselink.ico");
            if (stream != null) return new Icon(stream);
        }
        catch { }
        return SystemIcons.Application;
    }

    private void ShowAbout()
    {
        MessageBox.Show(
            Program.CreditLine + "\n\n" +
            "0.7.0 (wishlist: UI automation tree with password fields skipped, cropped window screenshots with delta hash, file search + patch/undo, batch commands + persistent shell, event feed, DPAPI memory-vault replica + file index — each its own grant; 0.6.1 icon, chosen by Ivan; 0.6.0 eyeballs: window list, foreground window, and screen-change hash behind their own grant; " +
            "0.5.1 renamed Janus to MuseLink; 0.5.0 added direct file, clipboard, and command powers in approved folders, each its own grant. " +
            "All grants are off by default, require local approval for 30 minutes " +
            "or until stopped, and reset when MuseLink restarts. " +
            "The token rotates on startup by default, so your Muse must be re-paired " +
            "through the secure page after each restart. " +
            "Trusted mode keeps all grants live while the paired token is active; rotation, Stop, or the kill switch turns it off.",
            "About MuseLink", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void RotateToken()
    {
        var answer = MessageBox.Show(
            "Rotate the token? The old token stops working immediately, all grants " +
            "and jobs stop, and your Muse must be re-paired with the new token " +
            "through the secure page (never paste it into chat).",
            Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes) return;

        StopControl("token-rotated");
        _config.Token = AppConfig.GenerateToken();
        _config.Save();
        _tokenBox.Text = _config.Token;
        AuditLog.Write("TOKEN rotated reason=manual");
        if (_config.TunnelEnabled) _tunnel.Start();
        RefreshStatus();
        _tray.ShowBalloonTip(3000, Program.AppName,
            "Token rotated. Re-pair your Muse through the secure page.", ToolTipIcon.Warning);
    }

    private void SaveAndRestartServer()
    {
        if (!IPAddress.TryParse(_bindBox.Text.Trim(), out var address))
        {
            MessageBox.Show("Enter a valid IP address, such as 127.0.0.1.",
                Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!IPAddress.IsLoopback(address))
        {
            var answer = MessageBox.Show(
                "Warning: this is not a loopback address. Only bind to a private Tailscale IP you control. " +
                "Never bind to 0.0.0.0 or a public address for this prototype.\n\nContinue?",
                Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) return;
        }

        StopControl("server-settings-changed");
        _config.BindAddress = address.ToString();
        _config.Port = (int)_portBox.Value;
        _config.Save();
        StartServer();
        RefreshStatus();
    }

    private void StartServer()
    {
        try
        {
            _server.Start();
        }
        catch (Exception ex)
        {
            AuditLog.Write($"SERVER start-failed type={ex.GetType().Name}");
            MessageBox.Show(
                $"Could not start the local server on {_config.BindAddress}:{_config.Port}.\n\n{ex.Message}",
                Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // NotifyIcon.Text throws ArgumentException at >=128 chars; with all
    // 0.7.0 grants live the tooltip exceeds that. Always truncate.
    private void SetTrayText(string text)
    {
        const int MaxTrayText = 127;
        if (string.IsNullOrEmpty(text)) text = Program.AppName;
        if (text.Length > MaxTrayText)
            text = text[..(MaxTrayText - 1)].TrimEnd() + "…";
        if (_tray.Text != text) _tray.Text = text;
    }

    private void RefreshStatus()
    {
        bool active = _session.AnyActive;
        if (_wasActive && !active && !_session.TrustedMode)
        {
            _session.Stop("expired");
            _tray.ShowBalloonTip(3000, Program.AppName,
                "The approved session expired. All grants are OFF and jobs were stopped.", ToolTipIcon.Info);
        }
        _wasActive = active;

        var grants = new List<string>();
        if (_session.IsActive) grants.Add("screen+input");
        if (_session.BuildAllowed) grants.Add("build jobs");
        if (_session.DownloadAllowed) grants.Add("download");
        if (_session.RunAllowed) grants.Add("run");
        if (_session.WorkerAllowed) grants.Add("worker");
        if (_session.FilesAllowed) grants.Add("files");
        if (_session.ClipboardAllowed) grants.Add("clipboard");
        if (_session.ExecAllowed) grants.Add("commands");
        if (_session.ShellAllowed) grants.Add("shell");
        if (_session.EyesAllowed) grants.Add("eyeballs");
        if (_session.UiAllowed) grants.Add("UI automation");
        if (_session.EventsAllowed) grants.Add("events");
        if (_session.VaultAllowed) grants.Add("vault");
        string sessionText = !active
            ? "ALL GRANTS OFF"
            : _session.TrustedMode
                ? $"TRUSTED MODE ({string.Join(", ", grants)}) while token is active"
                : _session.Untimed
                ? $"ALLOWED ({string.Join(", ", grants)}) until you stop it (untimed; resets on restart)"
                : $"ALLOWED ({string.Join(", ", grants)}) until {_session.ExpiresAt:HH:mm:ss} local time";
        string serverText = _server.IsRunning
            ? $"Server: http://{_config.BindAddress}:{_config.Port}"
            : "Server: stopped";
        bool museActive = DateTimeOffset.Now - ControlServer.LastRequestAt <
            TimeSpan.FromSeconds(10);
        _activeLabel.Text = _session.Paused ? "⏸ Muse paused"
            : museActive ? "● Muse active" : "○ Muse idle";
        _activeLabel.ForeColor = _session.Paused ? Color.DarkOrange
            : museActive ? Color.DarkRed : Color.DimGray;
        _statusLabel.Text = $"{sessionText}\n{serverText}";
        _statusLabel.ForeColor = active ? Color.DarkRed : Color.DarkGreen;
        SetTrayText(active
            ? $"MuseLink — ALLOWED{(_session.Untimed ? " (untimed)" : "")}: {string.Join(", ", grants)}"
            : "MuseLink — all grants OFF");

        _warningLabel.Text = IPAddress.TryParse(_config.BindAddress, out var address) &&
                             !IPAddress.IsLoopback(address)
            ? "WARNING: bound beyond this PC. Use only a private Tailscale IP, keep the token secret, and stop control when finished."
            : "Bound to this PC only. Muse in chat cannot reach it until a later secure pairing phase is set up.";
    }

    private void ExitApp()
    {
        _reallyExit = true;
        StopControl("app-exit", disableTrusted: false);
        _tunnel.Dispose();
        _server.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { UnregisterHotKey(Handle, HotkeyId); } catch { }
            _timer.Dispose();
            _server.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }
}
