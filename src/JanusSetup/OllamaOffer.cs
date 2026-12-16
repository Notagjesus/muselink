using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

// Optional Ollama offer (0.6.0, Ivan's direction for friends).
// Strictly opt-in: nothing bundled, checkboxes start unchecked,
// download only from official ollama.com over HTTPS with redirect
// host allowlist, Authenticode signer must name Ollama Inc. and
// WinVerifyTrust must pass, installer runs visibly (never silent),
// model pull is separate opt-in in a visible console. Declining is
// fine: worker grant reports Ollama unavailable.
//
// VRAM tiers (Ivan: never offer a model they can't use):
//   >= ~8 GB VRAM : qwen2.5-coder:7b (~4.7 GB, Apache-2.0) — fits
//                   with context headroom on an 8 GB card.
//   4-8 GB VRAM   : qwen2.5-coder:3b (~1.9 GB, Qwen Research
//                   Licence, non-commercial only — shown in UI).
//   <4 GB/unknown : 3b only if >=16 GB system RAM (CPU, slow,
//                   warned); otherwise no model offered at all.
// User may override DOWN to a smaller tier, never up past what fits.
// Licence/source check 2026-12-15: Ollama MIT (github.com/ollama/
// ollama); official OllamaSetup.exe from ollama.com/download signed
// by Ollama Inc., per-user, no admin.
internal static class OllamaOffer
{
    private const string OfficialDownloadUrl = "https://ollama.com/download/OllamaSetup.exe";
    private const long MaxInstallerBytes = 3L * 1024 * 1024 * 1024;

    internal sealed record ModelTier(string Model, string Size, string Licence, string Why);

    internal static string FindOllama()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Ollama", "ollama.exe"),
            Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFiles), "Ollama", "ollama.exe")
        };
        foreach (string candidate in candidates)
            if (File.Exists(candidate)) return candidate;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), "ollama.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    // --- Hardware detection: nvidia-smi, then DXGI, then RAM. ---
    internal static (long vramMiB, string gpuName, long ramMiB) DetectHardware()
    {
        var (vram, name) = FromNvidiaSmi();
        if (vram <= 0) (vram, name) = FromDxgi();
        return (vram, name, SystemRamMiB());
    }

    private static (long, string) FromNvidiaSmi()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi",
                "--query-gpu=name,memory.total --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(psi);
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            long best = 0; string bestName = "";
            foreach (string line in output.Split('\n'))
            {
                string[] parts = line.Split(',');
                if (parts.Length == 2 && long.TryParse(parts[1].Trim(), out long mib) && mib > best)
                {
                    best = mib; bestName = parts[0].Trim();
                }
            }
            return (best, bestName);
        }
        catch { return (0, ""); }
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory(ref Guid riid, out IntPtr factory);

    // Minimal DXGI COM walk: IDXGIFactory::EnumAdapters (vtable 7),
    // IDXGIAdapter::GetDesc (vtable 8). DXGI_ADAPTER_DESC layout:
    // WCHAR Description[128], UINT VendorId/DeviceId/SubSysId/Revision,
    // SIZE_T DedicatedVideoMemory, DedicatedSystemMemory,
    // SharedSystemMemory, LUID (8 bytes).
    private static (long, string) FromDxgi()
    {
        try
        {
            var iid = new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"); // IDXGIFactory
            if (CreateDXGIFactory(ref iid, out IntPtr factory) != 0 || factory == IntPtr.Zero)
                return (0, "");
            try
            {
                IntPtr vtable = Marshal.ReadIntPtr(factory);
                var enumAdapters = Marshal.GetDelegateForFunctionPointer<EnumAdaptersFn>(
                    Marshal.ReadIntPtr(vtable, 7 * IntPtr.Size));
                long best = 0; string bestName = "";
                for (uint i = 0; i < 16; i++)
                {
                    if (enumAdapters(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero)
                        break;
                    try
                    {
                        IntPtr adapterVtable = Marshal.ReadIntPtr(adapter);
                        var getDesc = Marshal.GetDelegateForFunctionPointer<GetDescFn>(
                            Marshal.ReadIntPtr(adapterVtable, 8 * IntPtr.Size));
                        int descSize = 128 * 2 + 16 + IntPtr.Size * 3 + 8;
                        IntPtr desc = Marshal.AllocHGlobal(descSize);
                        try
                        {
                            if (getDesc(adapter, desc) == 0)
                            {
                                string name = Marshal.PtrToStringUni(desc, 128).TrimEnd('\0');
                                long dedicated = Marshal.ReadIntPtr(
                                    desc, 128 * 2 + 16).ToInt64();
                                long mib = dedicated / (1024 * 1024);
                                // Skip software/basic adapters.
                                if (mib > best && !name.Contains(
                                        "Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                                {
                                    best = mib; bestName = name;
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(desc); }
                    }
                    finally { Marshal.Release(adapter); }
                }
                return (best, bestName);
            }
            finally { Marshal.Release(factory); }
        }
        catch { return (0, ""); }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdaptersFn(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDescFn(IntPtr adapter, IntPtr desc);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private static long SystemRamMiB()
    {
        try
        {
            var status = new MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
            };
            return GlobalMemoryStatusEx(ref status)
                ? (long)(status.TotalPhys / (1024 * 1024))
                : 0;
        }
        catch { return 0; }
    }

    // Tiers the hardware can actually run, best first. Empty = offer
    // no model (installing Ollama alone is still allowed).
    internal static List<ModelTier> TiersFor(long vramMiB, long ramMiB)
    {
        var tiers = new List<ModelTier>();
        if (vramMiB >= 7500)
            tiers.Add(new ModelTier("qwen2.5-coder:7b", "about 4.7 GB",
                "Apache-2.0 licence",
                "fits your ~8 GB+ card with room left for context"));
        if (vramMiB >= 4000)
            tiers.Add(new ModelTier("qwen2.5-coder:3b", "about 1.9 GB",
                "Qwen Research Licence (non-commercial use only)",
                "fits your card with room left for context"));
        else if (ramMiB >= 16000)
            tiers.Add(new ModelTier("qwen2.5-coder:3b", "about 1.9 GB",
                "Qwen Research Licence (non-commercial use only)",
                "no big GPU detected; runs on CPU/RAM and will be slow"));
        return tiers;
    }

    public static void Show()
    {
        try
        {
            var (vram, gpu, ram) = DetectHardware();
            using var form = new OllamaOfferForm(FindOllama(), vram, gpu, ram);
            form.ShowDialog();
        }
        catch
        {
            // The offer must never break a MuseLink install.
        }
    }

    internal static async Task<string> DownloadAndRunInstallerAsync(
        IProgress<string> progress, CancellationToken cancellationToken)
    {
        progress.Report("Downloading OllamaSetup.exe from ollama.com (about 2 GB)...");
        string target = Path.Combine(Path.GetTempPath(), "OllamaSetup.exe");
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MuseLink-Setup/0.6.1");

        string url = OfficialDownloadUrl;
        for (int hop = 0; hop < 6; hop++)
        {
            var uri = new Uri(url);
            if (uri.Scheme != Uri.UriSchemeHttps || !IsAllowedHost(uri.Host))
                throw new InvalidOperationException(
                    $"Refusing download from untrusted source: {uri.Host}");
            using var response = await client.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect)
            {
                url = response.Headers.Location?.ToString()
                      ?? throw new InvalidOperationException("Download redirect had no location.");
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaxInstallerBytes)
                throw new InvalidOperationException("Ollama installer is unexpectedly large; refusing.");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                target, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[1024 * 1024];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                total += read;
                if (total > MaxInstallerBytes)
                    throw new InvalidOperationException("Ollama installer exceeded size cap; refusing.");
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                progress.Report($"Downloading OllamaSetup.exe from ollama.com... {total / (1024 * 1024)} MB");
            }
            break;
        }

        progress.Report("Verifying Ollama's digital signature...");
        if (!VerifyOllamaSignature(target))
        {
            try { File.Delete(target); } catch { }
            throw new InvalidOperationException(
                "Downloaded installer is not validly signed by Ollama Inc.; refusing to run it.");
        }

        progress.Report("Running the Ollama installer (its own window; not silent)...");
        using var installer = Process.Start(new ProcessStartInfo(target)
        {
            UseShellExecute = true
        }) ?? throw new InvalidOperationException("Could not start the Ollama installer.");
        await installer.WaitForExitAsync(cancellationToken);
        if (installer.ExitCode != 0)
            throw new InvalidOperationException(
                $"Ollama installer exited with code {installer.ExitCode}.");
        return FindOllama()
            ?? throw new InvalidOperationException(
                "Ollama installed but ollama.exe was not found; restart and pull a model manually.");
    }

    private static bool IsAllowedHost(string host) =>
        host.Equals("ollama.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".ollama.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static bool VerifyOllamaSignature(string path)
    {
        try
        {
            using var cert = new X509Certificate2(
                X509Certificate.CreateFromSignedFile(path));
            if (!cert.Subject.Contains("Ollama", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        catch { return false; }
        return WinVerifyTrustFile(path);
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    private static bool WinVerifyTrustFile(string path)
    {
        var actionId = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var fileInfo = new WinTrustFileInfo
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = path
        };
        IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            var data = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2,
                RevocationChecks = 0,
                UnionChoice = 1,
                FileInfo = fileInfoPtr,
                StateAction = 1
            };
            IntPtr dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
            try
            {
                Marshal.StructureToPtr(data, dataPtr, false);
                int result = WinVerifyTrust(IntPtr.Zero, ref actionId, dataPtr);
                var close = Marshal.PtrToStructure<WinTrustData>(dataPtr);
                close.StateAction = 2;
                Marshal.StructureToPtr(close, dataPtr, false);
                WinVerifyTrust(IntPtr.Zero, ref actionId, dataPtr);
                return result == 0;
            }
            finally { Marshal.FreeHGlobal(dataPtr); }
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(fileInfoPtr); }
    }

    internal static void PullModel(string ollamaExe, string model)
    {
        // Visible console; structured args, no shell string.
        var psi = new ProcessStartInfo(ollamaExe, $"pull {model}")
        {
            UseShellExecute = true
        };
        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Could not start ollama pull.");
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"ollama pull {model} exited with code {process.ExitCode}.");
    }
}

internal sealed class OllamaOfferForm : Form
{
    private readonly string _existingOllama;
    private readonly List<OllamaOffer.ModelTier> _tiers;
    private readonly CheckBox _installBox = new();
    private readonly CheckBox _modelBox = new();
    private readonly ComboBox _modelChoice = new();
    private readonly Label _status = new();
    private readonly Button _continue = new();
    private readonly Button _skip = new();

    public OllamaOfferForm(string existingOllama, long vramMiB, string gpuName, long ramMiB)
    {
        _existingOllama = existingOllama;
        _tiers = OllamaOffer.TiersFor(vramMiB, ramMiB);

        Text = "Optional: local AI worker (Ollama)";
        Width = 660;
        Height = 500;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        string hardware = vramMiB > 0
            ? $"Video card: {(gpuName.Length > 0 ? gpuName + ", " : "")}" +
              $"{vramMiB / 1024.0:0.#} GB VRAM. System RAM: {ramMiB / 1024.0:0.#} GB."
            : $"Video card memory not detected. System RAM: {ramMiB / 1024.0:0.#} GB.";
        string tierText = _tiers.Count > 0
            ? $"Suggested model: {_tiers[0].Model} — {_tiers[0].Why}. " +
              "You may pick a smaller one below, never a bigger one than fits."
            : "No starter model is offered: this PC does not have enough " +
              "VRAM/RAM to run one usefully, so we won't offer one you can't use.";

        var intro = new Label
        {
            Text =
                "MuseLink's local-worker grant lets your Muse use a free local " +
                "AI model on this PC through Ollama. Ollama is not bundled with " +
                "MuseLink and nothing below happens unless you tick a box.\n\n" +
                (existingOllama != null
                    ? $"Ollama is already installed ({existingOllama})."
                    : "Ollama was not found on this PC.") +
                $"\n{hardware}\n{tierText}",
            Location = new Point(20, 16),
            Size = new Size(610, 140)
        };

        _installBox.Text =
            "Download the official Ollama installer from ollama.com (about 2 GB, " +
            "signature verified as Ollama Inc.) and run it";
        _installBox.Location = new Point(20, 168);
        _installBox.Size = new Size(610, 40);
        _installBox.Checked = false;
        _installBox.Enabled = existingOllama == null;
        if (existingOllama != null)
            _installBox.Text = "Ollama already installed — nothing to download";

        _modelBox.Text = "Then download the starter model selected below";
        _modelBox.Location = new Point(20, 218);
        _modelBox.Size = new Size(610, 28);
        _modelBox.Checked = false;
        _modelBox.Enabled = _tiers.Count > 0;

        _modelChoice.Location = new Point(44, 250);
        _modelChoice.Size = new Size(586, 28);
        _modelChoice.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (var tier in _tiers)
            _modelChoice.Items.Add(
                $"{tier.Model}  ({tier.Size}, {tier.Licence})");
        if (_tiers.Count > 0) _modelChoice.SelectedIndex = 0;
        _modelChoice.Enabled = _tiers.Count > 0;

        var note = new Label
        {
            Text =
                "Skip both and MuseLink works as normal; the local-worker grant " +
                "will simply report Ollama unavailable until you install it yourself " +
                "from https://ollama.com/download .",
            Location = new Point(20, 292),
            Size = new Size(610, 44),
            ForeColor = Color.DimGray
        };

        _status.Location = new Point(20, 342);
        _status.Size = new Size(610, 52);

        _continue.Text = "Continue";
        _continue.Location = new Point(380, 410);
        _continue.Size = new Size(120, 36);
        _continue.Click += async (_, _) => await RunSelectedAsync();

        _skip.Text = "Skip (do nothing)";
        _skip.Location = new Point(510, 410);
        _skip.Size = new Size(130, 36);
        _skip.Click += (_, _) => Close();

        Controls.AddRange(new Control[]
        {
            intro, _installBox, _modelBox, _modelChoice, note,
            _status, _continue, _skip
        });
        AcceptButton = _skip;
        CancelButton = _skip;
    }

    private async Task RunSelectedAsync()
    {
        if (!_installBox.Checked && !_modelBox.Checked)
        {
            Close();
            return;
        }
        _continue.Enabled = false;
        _skip.Enabled = false;
        _installBox.Enabled = false;
        _modelBox.Enabled = false;
        _modelChoice.Enabled = false;
        try
        {
            string ollama = _existingOllama;
            if (_installBox.Checked)
            {
                var progress = new Progress<string>(text => _status.Text = text);
                ollama = await OllamaOffer.DownloadAndRunInstallerAsync(
                    progress, CancellationToken.None);
            }
            if (_modelBox.Checked)
            {
                if (ollama == null)
                    throw new InvalidOperationException(
                        "Ollama is not installed, so no model can be downloaded.");
                string model = _tiers[_modelChoice.SelectedIndex].Model;
                _status.Text = $"Downloading {model} in a console window...";
                await Task.Run(() => OllamaOffer.PullModel(ollama, model));
            }
            _status.Text = "Done. The local-worker grant can now use Ollama.";
            MessageBox.Show(
                "Ollama setup finished. In MuseLink, tick the local-worker " +
                "grant (or trusted mode) when you want your Muse to use it.",
                "MuseLink Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = "Ollama setup did not finish: " + ex.Message +
                           "\nMuseLink itself is installed and unaffected.";
            _skip.Enabled = true;
            _skip.Text = "Close";
        }
    }
}
