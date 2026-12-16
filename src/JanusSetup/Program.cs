using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;

// MuseLink (Project Janus) installer. Tailscale is NOT bundled:
// friends install it separately (see FIRST-RUN.txt). Per-user install, Start Menu
// and desktop shortcuts, uninstaller. Run with /uninstall to remove.
// Silent install: /silent (alias /S) — no dialogs, no Ollama offer, no
// launch prompt; exit 0 on success, 1 on failure, 2 on bad usage; log to
// %TEMP%\MuseLink-Setup.log (or /log=<path>). /uninstall /silent likewise.
// Created by Ivan Shaw with Deadalus (Muse), a team effort, 2026-12-14.
internal static class Program
{
    private static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "MuseLink");

    private static bool Silent;
    private static string LogPath;

    private static void Log(string message)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message;
        try { Console.WriteLine(line); } catch { }
        if (LogPath != null)
            try { File.AppendAllText(LogPath, line + Environment.NewLine); } catch { }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Silent = args.Any(a =>
            a.Equals("/silent", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        string logArg = args.FirstOrDefault(a =>
            a.StartsWith("/log=", StringComparison.OrdinalIgnoreCase));
        if (Silent)
            LogPath = logArg != null ? logArg.Substring(5)
                : Path.Combine(Path.GetTempPath(), "MuseLink-Setup.log");

        bool uninstall = args.Any(a =>
            a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        if (uninstall) return Uninstall();

        if (Silent)
        {
            Log("MuseLink 0.7.0 silent install starting. Target: " + InstallDir);
            try
            {
                Install();
                Log("Silent install succeeded. Ollama offer skipped; not launching.");
                return 0;
            }
            catch (Exception ex)
            {
                Log("Silent install FAILED: " + ex);
                return 1;
            }
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var answer = MessageBox.Show(
            "Install MuseLink 0.7.0?\n\n" +
            "MuseLink (Project Janus) is the doorway on your PC: it allows " +
            "your Muse to work on this computer only while you allow it. " +
            "Grants are off by default; you stay in control with a kill switch.\n\n" +
            "You also need Tailscale (free, installed separately — it is " +
            "never bundled with MuseLink) so your Muse can reach this PC. " +
            "FIRST-RUN.txt walks through it step by step.\n\n" +
            "Installs per-user to:\n" + InstallDir + "\n\n" +
            "Created by Ivan Shaw with Deadalus (Muse), a team effort. " +
            "Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.",
            "MuseLink Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (answer != DialogResult.OK) return 2;

        try
        {
            Install();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Install failed: " + ex.Message, "MuseLink Setup",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        // Optional Ollama offer (0.6.0): opt-in only, unchecked by
        // default; declining leaves the worker grant unavailable.
        OllamaOffer.Show();

        var launch = MessageBox.Show(
            "MuseLink installed.\n\n" +
            "Next (see FIRST-RUN.txt in the install folder):\n" +
            "1. Install Tailscale and sign in (free; not bundled).\n" +
            "2. In PowerShell run:  tailscale serve --bg 8765\n" +
            "3. Open MuseLink and copy its token into your Muse's secure " +
            "connector page (never paste it into chat).\n" +
            "4. Tick the grants you allow, or Trust your Muse.\n\n" +
            "Launch MuseLink now?",
            "MuseLink Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (launch == DialogResult.Yes)
            Process.Start(new ProcessStartInfo(
                Path.Combine(InstallDir, "MuseLink.exe")) { UseShellExecute = true });
        return 0;
    }

    private static void Install()
    {
        Directory.CreateDirectory(InstallDir);
        using var payload = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("payload missing");
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(InstallDir, entry.FullName));
            if (!target.StartsWith(Path.GetFullPath(InstallDir), StringComparison.OrdinalIgnoreCase))
                continue; // traversal guard
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // Retry: old MuseLink may still be exiting / unlocking its exe.
            for (int attempt = 0; ; attempt++)
            {
                try { entry.ExtractToFile(target, overwrite: true); break; }
                catch (IOException) when (attempt < 30) { Thread.Sleep(1000); }
            }
        }

        // Uninstaller is a copy of this setup exe.
        string self = Environment.ProcessPath;
        string uninstaller = Path.Combine(InstallDir, "Uninstall.exe");
        if (!string.Equals(self, uninstaller, StringComparison.OrdinalIgnoreCase))
            File.Copy(self, uninstaller, overwrite: true);

        string museLinkExe = Path.Combine(InstallDir, "MuseLink.exe");
        string startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MuseLink");
        Directory.CreateDirectory(startMenu);
        CreateShortcut(Path.Combine(startMenu, "MuseLink.lnk"), museLinkExe);
        CreateShortcut(Path.Combine(startMenu, "First-run guide.lnk"),
            Path.Combine(InstallDir, "FIRST-RUN.txt"));
        CreateShortcut(Path.Combine(startMenu, "Uninstall MuseLink.lnk"),
            uninstaller, "/uninstall");
        CreateShortcut(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "MuseLink.lnk"),
            museLinkExe);
        RemoveLegacyJanusShortcuts();

        using var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink");
        key.SetValue("DisplayName", "MuseLink (Project Janus) — Muse Windows Companion Prototype");
        key.SetValue("UninstallString", $"\"{uninstaller}\" /uninstall");
        key.SetValue("DisplayVersion", "0.7.0");
        key.SetValue("DisplayIcon", museLinkExe + ",0");
        key.SetValue("Publisher", "Ivan Shaw with Deadalus (Muse)");
        key.SetValue("InstallLocation", InstallDir);
    }

    private static int Uninstall()
    {
        if (Silent) Log("MuseLink silent uninstall starting.");
        else
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var answer = MessageBox.Show(
                "Uninstall MuseLink? Your settings, audit log and jobs in " +
                "%APPDATA%\\MuseLink are kept.",
                "MuseLink Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (answer != DialogResult.OK) return 2;
        }

        string startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MuseLink");
        TryDelete(Path.Combine(startMenu, "MuseLink.lnk"));
        TryDelete(Path.Combine(startMenu, "First-run guide.lnk"));
        TryDelete(Path.Combine(startMenu, "Uninstall MuseLink.lnk"));
        try { Directory.Delete(startMenu); } catch { }
        TryDelete(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "MuseLink.lnk"));
        RemoveLegacyJanusShortcuts();
        foreach (string file in new[]
                 { "MuseLink.exe", "FIRST-RUN.txt", "README.md", "TUNNEL.md", "LICENSE-NOTICE.txt" })
            TryDelete(Path.Combine(InstallDir, file));
        Registry.CurrentUser.DeleteSubKeyTree(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseLink", false);
        if (Silent) Log("Silent uninstall succeeded.");
        else MessageBox.Show("MuseLink uninstalled.", "MuseLink Setup",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        // Self-delete the uninstaller after exit.
        string self = Environment.ProcessPath;
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c timeout /t 2 /nobreak >nul & del \"{self}\" & rmdir \"{InstallDir}\"")
        { CreateNoWindow = true, UseShellExecute = false });
        return 0;
    }

    // 0.5.1 rename: remove pre-rename Janus shortcuts/registry entry
    // so friends/Ivan don't end up with two launchers. User data in
    // %APPDATA%\Janus is NOT touched here; MuseLink migrates it.
    private static void RemoveLegacyJanusShortcuts()
    {
        string legacyMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Janus");
        TryDelete(Path.Combine(legacyMenu, "Janus.lnk"));
        TryDelete(Path.Combine(legacyMenu, "First-run guide.lnk"));
        TryDelete(Path.Combine(legacyMenu, "Uninstall Janus.lnk"));
        try { Directory.Delete(legacyMenu); } catch { }
        TryDelete(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "Janus.lnk"));
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Janus", false);
        }
        catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void CreateShortcut(string linkPath, string target, string arguments = "")
    {
        // WScript.Shell via late binding; no extra dependencies.
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic shortcut = shell.CreateShortcut(linkPath);
        shortcut.TargetPath = target;
        shortcut.Arguments = arguments;
        shortcut.WorkingDirectory = Path.GetDirectoryName(target);
        shortcut.Description = "MuseLink (Project Janus) — Muse Windows Companion Prototype";
        // Shortcut icon from the target exe (embedded MuseLink icon).
        try { shortcut.IconLocation = target + ",0"; } catch { }
        shortcut.Save();
    }
}
