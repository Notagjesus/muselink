using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Microsoft.Win32;

// MuseLink (Project Janus) installer. Tailscale is NOT bundled:
// friends install it separately (see FIRST-RUN.txt). Per-user install, Start Menu
// and desktop shortcuts, uninstaller. Run with /uninstall to remove.
// Created by Ivan Shaw with Daedalus (Muse), a team effort, 2026-12-14.
internal static class Program
{
    private static string InstallDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "MuseLink");

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool uninstall = args.Any(a =>
            a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
        if (uninstall) { Uninstall(); return; }

        var answer = MessageBox.Show(
            "Install MuseLink 0.6.1?\n\n" +
            "MuseLink (Project Janus) is the doorway on your PC: it allows " +
            "your Muse to work on this computer only while you allow it. " +
            "Grants are off by default; you stay in control with a kill switch.\n\n" +
            "You also need Tailscale (free, installed separately — it is " +
            "never bundled with MuseLink) so your Muse can reach this PC. " +
            "FIRST-RUN.txt walks through it step by step.\n\n" +
            "Installs per-user to:\n" + InstallDir + "\n\n" +
            "Created by Ivan Shaw with Daedalus (Muse), a team effort. " +
            "Unofficial prototype; not endorsed by Meta, Facebook, Muse, or Google.",
            "MuseLink Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (answer != DialogResult.OK) return;

        try
        {
            Install();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Install failed: " + ex.Message, "MuseLink Setup",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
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
            entry.ExtractToFile(target, overwrite: true);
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
        key.SetValue("DisplayVersion", "0.6.1");
        key.SetValue("DisplayIcon", museLinkExe + ",0");
        key.SetValue("Publisher", "Ivan Shaw with Daedalus (Muse)");
        key.SetValue("InstallLocation", InstallDir);
    }

    private static void Uninstall()
    {
        var answer = MessageBox.Show(
            "Uninstall MuseLink? Your settings, audit log and jobs in " +
            "%APPDATA%\\MuseLink are kept.",
            "MuseLink Setup", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;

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
        MessageBox.Show("MuseLink uninstalled.", "MuseLink Setup",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        // Self-delete the uninstaller after exit.
        string self = Environment.ProcessPath;
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c timeout /t 2 /nobreak >nul & del \"{self}\" & rmdir \"{InstallDir}\"")
        { CreateNoWindow = true, UseShellExecute = false });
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
