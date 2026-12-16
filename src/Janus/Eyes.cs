using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Janus;

// Eyeballs (0.6.0): structured live state so Deadalus is not blind
// between screenshots. Own grant tier (default off, live in trusted
// mode, cleared by Stop/kill switch/token rotation).
//
// Privacy model:
// - /windows and /windows/foreground return window metadata only:
//   title, process name, pid, class, bounds, minimized/maximized,
//   foreground flag. No window contents, no text inside windows.
// - /screen/changed captures a downscaled frame in memory, hashes
//   its grayscale pixels, and discards the image. Nothing is stored
//   or returned except the hash, so polling is cheap and a real
//   screenshot is only taken when something actually changed.
// - Audit records counts and the changed flag only — never titles,
//   process names, or hashes.
// - UI Automation tree shipped in 0.7.0 as its own grant (UiService
//   in Wishlist.cs), password fields skipped entirely.
// - 0.7.0 performance: window list cached 500 ms, invalidated when
//   the foreground window changes; response carries cached/ageMs.
internal static class EyesService
{
    internal static AppConfig Config;

    private const int MaxWindows = 200;
    private const int MaxTitleChars = 512;
    private const int HashWidth = 64;
    private const int HashHeight = 36;
    private static readonly TimeSpan MinCaptureInterval = TimeSpan.FromMilliseconds(250);

    private static readonly object Gate = new();
    private static string _lastHash;
    private static DateTimeOffset _lastCapturedAt = DateTimeOffset.MinValue;
    private static DateTimeOffset _lastChangedAt = DateTimeOffset.MinValue;
    private static List<WindowInfo> _cachedWindows;
    private static DateTimeOffset _cachedAt = DateTimeOffset.MinValue;
    private static IntPtr _cachedForeground;
    private static readonly TimeSpan WindowCacheTtl = TimeSpan.FromMilliseconds(500);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    // DWM cloaking hides UWP/suspended windows that EnumWindows still
    // reports as visible; filtering them keeps the list honest.
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr hWnd, int attribute, out int value, int size);

    private const int DwmwaCloaked = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    internal sealed record WindowInfo(
        string Title, string Process, int Pid, string ClassName,
        int X, int Y, int Width, int Height,
        bool Minimized, bool Maximized, bool Foreground, IntPtr Hwnd = default);

    private static bool IsCloaked(IntPtr hWnd)
    {
        try
        {
            return DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0
                   && cloaked != 0;
        }
        catch
        {
            return false; // dwmapi unavailable: fall back to visibility only
        }
    }

    private static string ProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch
        {
            return "";
        }
    }

    private static WindowInfo Describe(IntPtr hWnd, IntPtr foreground)
    {
        int titleLength = Math.Min(GetWindowTextLength(hWnd), MaxTitleChars);
        var title = new StringBuilder(titleLength + 1);
        if (titleLength > 0) GetWindowText(hWnd, title, title.Capacity);

        var className = new StringBuilder(256);
        GetClassName(hWnd, className, className.Capacity);

        GetWindowThreadProcessId(hWnd, out uint pid);
        GetWindowRect(hWnd, out Rect rect);

        return new WindowInfo(
            Title: title.ToString(),
            Process: ProcessName((int)pid),
            Pid: (int)pid,
            ClassName: className.ToString(),
            X: rect.Left,
            Y: rect.Top,
            Width: Math.Max(0, rect.Right - rect.Left),
            Height: Math.Max(0, rect.Bottom - rect.Top),
            Minimized: IsIconic(hWnd),
            Maximized: IsZoomed(hWnd),
            Foreground: hWnd == foreground,
            Hwnd: hWnd);
    }

    private static object ToDto(WindowInfo w)
    {
        var screen = ScreenCapture.VirtualScreen;
        // Normalized 0-1000 centre, matching the mouse coordinate
        // space, so Deadalus can click a window it just listed.
        int centerX = screen.Width > 0
            ? Math.Clamp((int)Math.Round((w.X + w.Width / 2.0 - screen.Left) * 1000.0 / screen.Width), 0, 1000)
            : 0;
        int centerY = screen.Height > 0
            ? Math.Clamp((int)Math.Round((w.Y + w.Height / 2.0 - screen.Top) * 1000.0 / screen.Height), 0, 1000)
            : 0;
        return new
        {
            title = Config == null ? w.Title : SecurityService.RedactTitle(Config, w.Process, w.Title),
            process = w.Process,
            pid = w.Pid,
            className = w.ClassName,
            bounds = new { x = w.X, y = w.Y, width = w.Width, height = w.Height },
            center = new { x = centerX, y = centerY },
            minimized = w.Minimized,
            maximized = w.Maximized,
            foreground = w.Foreground
        };
    }

    internal static List<WindowInfo> Snapshot(out bool cached, out long ageMs)
    {
        lock (Gate)
        {
            IntPtr foreground = GetForegroundWindow();
            var now = DateTimeOffset.Now;
            ageMs = _cachedWindows == null ? 0 : (long)(now - _cachedAt).TotalMilliseconds;
            if (_cachedWindows != null && now - _cachedAt < WindowCacheTtl &&
                foreground == _cachedForeground)
            {
                cached = true;
                return _cachedWindows;
            }
            cached = false;
            ageMs = 0;
            var windows = new List<WindowInfo>();
            EnumWindows((hWnd, _) =>
            {
                if (windows.Count >= MaxWindows) return false;
                if (!IsWindowVisible(hWnd) || IsCloaked(hWnd)) return true;
                var info = Describe(hWnd, foreground);
                if (info.Title.Length == 0 && !info.Foreground) return true;
                windows.Add(info);
                return true;
            }, IntPtr.Zero);
            _cachedWindows = windows
                .OrderByDescending(w => w.Foreground)
                .ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cachedAt = now;
            _cachedForeground = foreground;
            return _cachedWindows;
        }
    }

    // Find a window by pid and/or title substring; foreground if neither.
    internal static WindowInfo Find(int? pid, string title)
    {
        var windows = Snapshot(out _, out _);
        if (pid == null && string.IsNullOrWhiteSpace(title))
            return windows.FirstOrDefault(w => w.Foreground) ?? windows.FirstOrDefault();
        return windows.FirstOrDefault(w =>
            (pid == null || w.Pid == pid.Value) &&
            (string.IsNullOrWhiteSpace(title) ||
             w.Title.Contains(title, StringComparison.OrdinalIgnoreCase)));
    }

    public static object Windows()
    {
        var ordered = Snapshot(out bool cached, out long ageMs);
        AuditLog.Write($"EYES windows count={ordered.Count} cached={cached}");
        return new
        {
            ok = true,
            count = ordered.Count,
            capped = ordered.Count >= MaxWindows,
            cached,
            ageMs,
            windows = ordered.Select(ToDto).ToArray()
        };
    }

    public static object Foreground()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            AuditLog.Write("EYES foreground count=0");
            return new { ok = true, window = (object)null };
        }
        var info = Describe(foreground, foreground);
        AuditLog.Write("EYES foreground count=1");
        return new { ok = true, window = ToDto(info) };
    }

    // Cheap change detection. `since` may be the hash from a previous
    // call (preferred) or an ISO-8601 timestamp. Returns the current
    // hash either way so the caller can poll with it next time.
    public static object ScreenChanged(string since)
    {
        lock (Gate)
        {
            var now = DateTimeOffset.Now;
            bool rateLimited = _lastHash != null && now - _lastCapturedAt < MinCaptureInterval;
            if (!rateLimited)
            {
                string hash = CaptureHash();
                if (_lastHash == null || hash != _lastHash)
                    _lastChangedAt = now;
                _lastHash = hash;
                _lastCapturedAt = now;
            }

            bool changed;
            if (string.IsNullOrWhiteSpace(since))
            {
                changed = true; // first poll: caller has seen nothing
            }
            else if (DateTimeOffset.TryParse(since, out var sinceTime) &&
                     !IsHexHash(since))
            {
                changed = _lastChangedAt > sinceTime;
            }
            else
            {
                changed = !string.Equals(since.Trim(), _lastHash, StringComparison.OrdinalIgnoreCase);
            }

            AuditLog.Write($"EYES screen-changed changed={changed} rateLimited={rateLimited}");
            var screen = ScreenCapture.VirtualScreen;
            return new
            {
                ok = true,
                changed,
                hash = _lastHash,
                capturedAt = _lastCapturedAt.ToString("o"),
                lastChangedAt = _lastChangedAt.ToString("o"),
                rateLimited,
                screen = new { width = screen.Width, height = screen.Height }
            };
        }
    }

    private static bool IsHexHash(string value) =>
        value.Length >= 16 && value.All(c =>
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    private static string CaptureHash()
    {
        var bounds = ScreenCapture.VirtualScreen;
        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(full))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

        using var small = new Bitmap(HashWidth, HashHeight, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(small))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            graphics.DrawImage(full, 0, 0, HashWidth, HashHeight);
        }

        // Grayscale bytes only; the bitmaps are disposed, never stored.
        var gray = new byte[HashWidth * HashHeight];
        var data = small.LockBits(
            new Rectangle(0, 0, HashWidth, HashHeight),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < HashHeight; y++)
            {
                IntPtr row = data.Scan0 + y * data.Stride;
                for (int x = 0; x < HashWidth; x++)
                {
                    int b = Marshal.ReadByte(row, x * 4);
                    int g = Marshal.ReadByte(row, x * 4 + 1);
                    int r = Marshal.ReadByte(row, x * 4 + 2);
                    gray[y * HashWidth + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                }
            }
        }
        finally
        {
            small.UnlockBits(data);
        }

        return Convert.ToHexString(SHA256.HashData(gray)).ToLowerInvariant();
    }
}
