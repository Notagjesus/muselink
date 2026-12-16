using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace Janus;

// Wishlist (0.7.0, Ivan approved all of Deadalus's list 2026-12-16):
// UI Automation tree, cropped window screenshots, file search + patch,
// batch commands + persistent shell, event feed, DPAPI memory-vault
// replica + file index, delta screenshots. Each behind its own grant
// (ui/events/vault new; eyes/files/exec/shell mapped), default off,
// live in trusted mode, cleared by Stop/kill switch/token rotation.
// Audit records counts/lengths/ids only — never contents, titles in
// audit, typed text, or values.

internal static class WishlistJson
{
    public static string Str(JsonElement root, string name, int max = 8192)
    {
        if (!root.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
            return null;
        string s = v.GetString() ?? "";
        if (s.Length > max) throw new ArgumentException($"{name} is too long");
        return s;
    }

    public static string Req(JsonElement root, string name, int max = 8192) =>
        Str(root, name, max) ?? throw new ArgumentException($"{name} must be a string");

    public static int Int(JsonElement root, string name, int fallback, int min, int max)
    {
        if (!root.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) ||
            n < min || n > max)
            throw new ArgumentException($"{name} must be an integer from {min} to {max}");
        return n;
    }

    public static bool Bool(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var v) &&
        (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : fallback;

    public static int QueryInt(Dictionary<string, string> q, string name,
        int fallback, int min, int max)
    {
        if (!q.TryGetValue(name, out string text) || string.IsNullOrWhiteSpace(text))
            return fallback;
        if (!int.TryParse(text, out int n) || n < min || n > max)
            throw new ArgumentException($"{name} must be an integer from {min} to {max}");
        return n;
    }
}

// Cropped window screenshot + delta/full-screen encode options.
// Hash is over the captured pixels (pre-encode), so an unchanged
// screen/window answers 304 with no image bytes at all.
internal static class CaptureService
{
    internal sealed record Shot(byte[] Data, string ContentType, string Hash, bool Unchanged);

    public static Shot Screen(Dictionary<string, string> q)
    {
        var bounds = ScreenCapture.VirtualScreen;
        return Capture(bounds, q, "screen");
    }

    public static Shot Window(AppConfig config, Dictionary<string, string> q)
    {
        int? pid = q.TryGetValue("pid", out string p) && int.TryParse(p, out int n) ? n : null;
        string title = q.TryGetValue("title", out string t) ? t : null;
        var window = EyesService.Find(pid, title)
            ?? throw new ArgumentException("window not found");
        if (SecurityService.IsBlocked(config, window.Process, window.Title))
        {
            AuditLog.Write("REDACTION blocked window screenshot refused");
            throw new UnauthorizedAccessException(
                "window is on the banking/password blocklist; screenshot refused");
        }
        if (window.Minimized)
            throw new ArgumentException("window is minimized; restore it first");
        var rect = Rectangle.Intersect(
            new Rectangle(window.X, window.Y, window.Width, window.Height),
            ScreenCapture.VirtualScreen);
        if (rect.Width < 1 || rect.Height < 1)
            throw new ArgumentException("window is off-screen");
        return Capture(rect, q, "window");
    }

    private static Shot Capture(Rectangle rect, Dictionary<string, string> q, string kind)
    {
        int maxWidth = WishlistJson.QueryInt(q, "maxWidth", 1600, 64, 3840);
        int quality = WishlistJson.QueryInt(q, "quality", 80, 10, 100);
        string format = (q.TryGetValue("format", out string f) ? f : "png")
            .ToLowerInvariant();
        if (format is not ("png" or "jpeg" or "jpg"))
            throw new ArgumentException("format must be png or jpeg");
        string sinceHash = q.TryGetValue("sinceHash", out string sh) ? sh : null;

        using var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
            g.CopyFromScreen(rect.Location, Point.Empty, rect.Size);

        string hash;
        using (var ms = new MemoryStream())
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, rect.Width, rect.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                for (int y = 0; y < rect.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(
                        data.Scan0 + y * data.Stride, row, 0, row.Length);
                    ms.Write(row, 0, rect.Width * 4);
                }
            }
            finally { bitmap.UnlockBits(data); }
            hash = Convert.ToHexString(SHA256.HashData(ms.ToArray())).ToLowerInvariant();
        }

        bool unchanged = !string.IsNullOrWhiteSpace(sinceHash) &&
            string.Equals(sinceHash.Trim(), hash, StringComparison.OrdinalIgnoreCase);
        AuditLog.Write($"CAPTURE {kind} {rect.Width}x{rect.Height} format={format} unchanged={unchanged}");
        if (unchanged)
            return new Shot(Array.Empty<byte>(),
                format == "png" ? "image/png" : "image/jpeg", hash, true);

        Bitmap output = bitmap;
        Bitmap scaled = null;
        try
        {
            if (rect.Width > maxWidth)
            {
                int height = Math.Max(1, (int)Math.Round(rect.Height * (maxWidth / (double)rect.Width)));
                scaled = new Bitmap(maxWidth, height, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(scaled);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(bitmap, 0, 0, maxWidth, height);
                output = scaled;
            }
            using var stream = new MemoryStream();
            if (format == "png")
            {
                output.Save(stream, ImageFormat.Png);
                return new Shot(stream.ToArray(), "image/png", hash, false);
            }
            var codec = ImageCodecInfo.GetImageEncoders()
                .First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            output.Save(stream, codec, parameters);
            return new Shot(stream.ToArray(), "image/jpeg", hash, false);
        }
        finally { scaled?.Dispose(); }
    }
}

// UI Automation tree + safe actions. Password elements (IsPassword)
// are skipped entirely — subtree included — so their names/values
// never leave the PC. Node ids are child-index paths from the root
// window ("0", "0.3", "0.3.1"); an action re-walks the same path.
internal static class UiService
{
    private const int MaxNameChars = 200;

    private static AutomationElement Root(int? pid, string title)
    {
        var window = EyesService.Find(pid, title)
            ?? throw new ArgumentException("window not found");
        var element = AutomationElement.FromHandle(window.Hwnd);
        return element ?? throw new ArgumentException("window has no UI Automation root");
    }

    private static int? ParsePid(string text) =>
        int.TryParse(text, out int n) ? n : null;

    private static int ParseCap(string text, int fallback, int min, int max) =>
        int.TryParse(text, out int n) ? Math.Clamp(n, min, max) : fallback;

    public static object Tree(AppConfig config, string pidText, string title, string depthText, string nodesText)
    {
        int maxDepth = ParseCap(depthText, 8, 1, 12);
        int maxNodes = ParseCap(nodesText, 500, 1, 2000);
        var rootWindow = EyesService.Find(ParsePid(pidText), title)
            ?? throw new ArgumentException("window not found");
        if (SecurityService.IsBlocked(config, rootWindow.Process, rootWindow.Title))
        {
            AuditLog.Write("REDACTION blocked UI tree refused");
            throw new UnauthorizedAccessException(
                "window is on the banking/password blocklist; UI tree refused");
        }
        var root = Root(ParsePid(pidText), title);
        int count = 0;
        bool capped = false;
        object node = Walk(root, "0", 0, maxDepth, maxNodes, ref count, ref capped);
        AuditLog.Write($"UI tree nodes={count} capped={capped}");
        return new { ok = true, count, capped, root = node };
    }

    private static object Walk(AutomationElement element, string path, int depth,
        int maxDepth, int maxNodes, ref int count, ref bool capped)
    {
        AutomationElement.AutomationElementInformation info;
        try { info = element.Current; }
        catch { return null; }
        if (info.IsPassword) return null; // skipped entirely
        if (count >= maxNodes) { capped = true; return null; }
        count++;

        var patterns = new List<string>();
        string value = null;
        bool? toggled = null;
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object vp))
            {
                patterns.Add("value");
                var v = (ValuePattern)vp;
                if (!v.Current.IsReadOnly)
                    value = Truncate(v.Current.Value);
            }
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out _)) patterns.Add("invoke");
            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object tp))
            {
                patterns.Add("toggle");
                toggled = ((TogglePattern)tp).Current.ToggleState == ToggleState.On;
            }
            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _)) patterns.Add("expandCollapse");
            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _)) patterns.Add("select");
        }
        catch { /* pattern races on live UI are expected */ }

        var children = new List<object>();
        if (depth < maxDepth)
        {
            try
            {
                var kids = element.FindAll(TreeScope.Children, Condition.TrueCondition);
                for (int i = 0; i < kids.Count; i++)
                {
                    if (count >= maxNodes) { capped = true; break; }
                    object child = Walk(kids[i], $"{path}.{i}", depth + 1,
                        maxDepth, maxNodes, ref count, ref capped);
                    if (child != null) children.Add(child);
                }
            }
            catch { /* window closed mid-walk */ }
        }

        var rect = info.BoundingRectangle;
        return new
        {
            id = path,
            name = Truncate(info.Name),
            controlType = info.ControlType?.ProgrammaticName?.Replace("ControlType.", ""),
            automationId = Truncate(info.AutomationId),
            className = Truncate(info.ClassName),
            bounds = rect.IsEmpty ? null : new
            {
                x = (int)rect.X, y = (int)rect.Y,
                width = (int)rect.Width, height = (int)rect.Height
            },
            enabled = info.IsEnabled,
            offscreen = info.IsOffscreen,
            patterns = patterns.ToArray(),
            value,
            toggled,
            children = children.ToArray()
        };
    }

    private static string Truncate(string text) =>
        string.IsNullOrEmpty(text) ? text ?? ""
        : text.Length <= MaxNameChars ? text : text[..MaxNameChars];

    public static object Action(AppConfig config, JsonElement root)
    {
        int? pid = root.TryGetProperty("pid", out var p) &&
            p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int n) ? n : null;
        string title = WishlistJson.Str(root, "title", 512);
        string path = WishlistJson.Req(root, "path", 128);
        string action = WishlistJson.Req(root, "action", 32);
        if (action is not ("invoke" or "setValue" or "toggle" or "expand" or "collapse" or "select"))
            throw new ArgumentException("action must be invoke, setValue, toggle, expand, collapse, or select");

        var actionWindow = EyesService.Find(pid, title)
            ?? throw new ArgumentException("window not found");
        if (SecurityService.IsBlocked(config, actionWindow.Process, actionWindow.Title))
            throw new UnauthorizedAccessException(
                "window is on the banking/password blocklist; UI action refused");
        var element = Resolve(Root(pid, title), path);
        if (action == "invoke")
            SecurityService.GateText(config, element.Current.Name, "UI invoke");
        if (element.Current.IsPassword)
            throw new UnauthorizedAccessException("password fields are never touched");

        switch (action)
        {
            case "invoke":
                if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out object ip))
                    throw new ArgumentException("element does not support invoke");
                ((InvokePattern)ip).Invoke();
                break;
            case "setValue":
            {
                string value = WishlistJson.Req(root, "value", 4096);
                if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out object vp))
                    throw new ArgumentException("element does not support setValue");
                var pattern = (ValuePattern)vp;
                if (pattern.Current.IsReadOnly)
                    throw new ArgumentException("element value is read-only");
                pattern.SetValue(value);
                break;
            }
            case "toggle":
                if (!element.TryGetCurrentPattern(TogglePattern.Pattern, out object tp))
                    throw new ArgumentException("element does not support toggle");
                ((TogglePattern)tp).Toggle();
                break;
            case "expand":
            case "collapse":
                if (!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object ep))
                    throw new ArgumentException("element does not support expand/collapse");
                if (action == "expand") ((ExpandCollapsePattern)ep).Expand();
                else ((ExpandCollapsePattern)ep).Collapse();
                break;
            case "select":
                if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object sp))
                    throw new ArgumentException("element does not support select");
                ((SelectionItemPattern)sp).Select();
                break;
        }
        AuditLog.Write($"UI action={action} depth={path.Split('.').Length}");
        return new { ok = true, action, path };
    }

    private static AutomationElement Resolve(AutomationElement root, string path)
    {
        string[] parts = path.Split('.');
        if (parts.Length == 0 || parts[0] != "0" || parts.Length > 13)
            throw new ArgumentException("path must be a node id from /ui/tree");
        var current = root;
        for (int i = 1; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out int index) || index < 0)
                throw new ArgumentException("path must be a node id from /ui/tree");
            var kids = current.FindAll(TreeScope.Children, Condition.TrueCondition);
            if (index >= kids.Count)
                throw new ArgumentException("element no longer exists; re-read /ui/tree");
            current = kids[index];
            if (current.Current.IsPassword)
                throw new UnauthorizedAccessException("password fields are never touched");
        }
        return current;
    }
}

// File search + patch editing inside approved roots (files grant).
// Search ignores .git/node_modules/bin/obj, binaries, and big files.
// Patch is atomic with a backup under %APPDATA%\MuseLink\backups and
// an undo id; audit records counts/ids only, never contents.
internal static class SearchPatchService
{
    private static readonly string[] SkipDirs =
        { ".git", "node_modules", "bin", "obj", ".vs", "__pycache__" };

    private static ApprovedRoot RootOf(AppConfig config, JsonElement root) =>
        DirectPaths.FindRoot(config, WishlistJson.Str(root, "root", 128))
        ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");

    internal static IEnumerable<string> Walk(string start, int maxFiles)
    {
        var stack = new Stack<string>();
        stack.Push(start);
        int seen = 0;
        while (stack.Count > 0 && seen < maxFiles)
        {
            string dir = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch { continue; }
            foreach (string file in files)
            {
                if (++seen > maxFiles) yield break;
                yield return file;
            }
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (SkipDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                    stack.Push(sub);
                }
            }
            catch { }
        }
    }

    private static bool GlobMatch(string name, string glob)
    {
        if (string.IsNullOrWhiteSpace(glob)) return true;
        string pattern = "^" + Regex.Escape(glob)
            .Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase);
    }

    public static object Search(AppConfig config, JsonElement root)
    {
        var approved = RootOf(config, root);
        string query = WishlistJson.Req(root, "query", 512);
        if (query.Length == 0) throw new ArgumentException("query must not be empty");
        string start = DirectPaths.Resolve(approved, WishlistJson.Str(root, "path", 1024) ?? "");
        if (!Directory.Exists(start)) throw new ArgumentException("path directory not found");
        string glob = WishlistJson.Str(root, "glob", 128);
        int maxResults = WishlistJson.Int(root, "maxResults", 200, 1, 1000);
        long maxBytes = WishlistJson.Int(root, "maxFileBytes", 1024 * 1024, 1024, 10 * 1024 * 1024);
        var comparison = WishlistJson.Bool(root, "caseSensitive", false)
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        var matches = new List<object>();
        int scanned = 0;
        foreach (string file in Walk(start, 20000))
        {
            if (matches.Count >= maxResults) break;
            if (!GlobMatch(Path.GetFileName(file), glob)) continue;
            var info = new FileInfo(file);
            if (info.Length > maxBytes) continue;
            scanned++;
            string[] lines;
            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (bytes.Take(8192).Contains((byte)0)) continue; // binary
                lines = Encoding.UTF8.GetString(bytes).Split('\n');
            }
            catch { continue; }
            for (int i = 0; i < lines.Length && matches.Count < maxResults; i++)
            {
                if (!lines[i].Contains(query, comparison)) continue;
                string text = lines[i].TrimEnd('\r').Trim();
                if (text.Length > 200) text = text[..200];
                matches.Add(new
                {
                    path = Path.GetRelativePath(
                        Path.GetFullPath(approved.Path), file).Replace('\\', '/'),
                    line = i + 1,
                    text
                });
            }
        }
        AuditLog.Write($"SEARCH root={approved.Id} scanned={scanned} matches={matches.Count}");
        return new
        {
            ok = true, root = approved.Id, scanned,
            capped = matches.Count >= maxResults, matches = matches.ToArray()
        };
    }

    private static string BackupDir =>
        Path.Combine(AppConfig.DataDirectory, "backups");

    public static object Patch(AppConfig config, JsonElement root)
    {
        var approved = RootOf(config, root);
        if (approved.ReadOnly)
            throw new UnauthorizedAccessException("approved root is read-only");
        string relative = WishlistJson.Req(root, "path", 1024);
        string full = DirectPaths.Resolve(approved, relative);
        if (!File.Exists(full)) throw new ArgumentException("file not found");
        if (new FileInfo(full).Length > FileService.MaxFileBytes)
            throw new ArgumentException("file exceeds the patch size cap");
        string original = File.ReadAllText(full);
        string updated;
        int replacements;

        string diff = WishlistJson.Str(root, "diff", 512 * 1024);
        if (diff != null)
        {
            updated = ApplyUnifiedDiff(original, diff, out replacements);
        }
        else
        {
            string find = WishlistJson.Req(root, "find", 256 * 1024);
            string replace = WishlistJson.Req(root, "replace", 256 * 1024);
            if (find.Length == 0) throw new ArgumentException("find must not be empty");
            replacements = CountOccurrences(original, find);
            int expected = WishlistJson.Int(root, "expectedCount", -1, -1, 100000);
            if (expected >= 0 && replacements != expected)
                throw new ArgumentException(
                    $"expected {expected} occurrence(s), found {replacements}; nothing changed");
            if (replacements == 0)
                throw new ArgumentException("find text not present; nothing changed");
            updated = original.Replace(find, replace);
        }

        string backupId = Guid.NewGuid().ToString("N")[..16];
        Directory.CreateDirectory(BackupDir);
        File.WriteAllText(Path.Combine(BackupDir, backupId + ".bak"), original);
        File.WriteAllText(Path.Combine(BackupDir, backupId + ".json"),
            JsonSerializer.Serialize(new
            {
                root = approved.Id, path = relative,
                sha256 = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(original))).ToLowerInvariant(),
                at = DateTimeOffset.Now.ToString("o")
            }));
        AtomicWrite(full, updated);
        AuditLog.Write($"PATCH root={approved.Id} replacements={replacements} backup={backupId}");
        return new
        {
            ok = true, root = approved.Id, path = relative,
            replacements, backupId,
            bytesBefore = Encoding.UTF8.GetByteCount(original),
            bytesAfter = Encoding.UTF8.GetByteCount(updated)
        };
    }

    public static object Undo(AppConfig config, JsonElement root)
    {
        string backupId = WishlistJson.Req(root, "backupId", 64);
        if (!Regex.IsMatch(backupId, "^[a-f0-9]{16}$"))
            throw new ArgumentException("invalid backupId");
        string metaPath = Path.Combine(BackupDir, backupId + ".json");
        string dataPath = Path.Combine(BackupDir, backupId + ".bak");
        if (!File.Exists(metaPath) || !File.Exists(dataPath))
            throw new ArgumentException("backup not found");
        using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
        var approved = DirectPaths.FindRoot(config,
            doc.RootElement.GetProperty("root").GetString())
            ?? throw new ArgumentException("approved root no longer exists");
        string relative = doc.RootElement.GetProperty("path").GetString();
        string full = DirectPaths.Resolve(approved, relative);
        string original = File.ReadAllText(dataPath);
        AtomicWrite(full, original);
        AuditLog.Write($"PATCH undo backup={backupId}");
        return new { ok = true, root = approved.Id, path = relative, backupId };
    }

    internal static void AtomicWrite(string full, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        string temp = full + ".muselink-tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, full, overwrite: true);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }

    private static int CountOccurrences(string text, string find)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(find, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += find.Length;
        }
        return count;
    }

    // Minimal unified-diff apply: hunks with @@ -a,b +c,d @@, context
    // and - lines must match exactly or nothing is written.
    private static string ApplyUnifiedDiff(string original, string diff, out int hunks)
    {
        string newline = original.Contains("\r\n") ? "\r\n" : "\n";
        var lines = original.Replace("\r\n", "\n").Split('\n').ToList();
        var diffLines = diff.Replace("\r\n", "\n").Split('\n');
        hunks = 0;
        int offset = 0;
        for (int i = 0; i < diffLines.Length; i++)
        {
            var match = Regex.Match(diffLines[i],
                @"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
            if (!match.Success) continue;
            hunks++;
            int oldStart = int.Parse(match.Groups[1].Value) - 1 + offset;
            var expected = new List<string>();
            var replacement = new List<string>();
            for (i++; i < diffLines.Length && !diffLines[i].StartsWith("@@"); i++)
            {
                string line = diffLines[i];
                if (line.StartsWith("---") || line.StartsWith("+++")) continue;
                if (line.Length == 0) continue;
                switch (line[0])
                {
                    case ' ': expected.Add(line[1..]); replacement.Add(line[1..]); break;
                    case '-': expected.Add(line[1..]); break;
                    case '+': replacement.Add(line[1..]); break;
                    case '\\': break; // "\ No newline at end of file"
                    default: throw new ArgumentException("unsupported diff line");
                }
            }
            i--; // outer loop re-reads the next hunk header
            if (oldStart < 0 || oldStart + expected.Count > lines.Count)
                throw new ArgumentException("diff hunk is out of range; nothing changed");
            for (int j = 0; j < expected.Count; j++)
                if (lines[oldStart + j] != expected[j])
                    throw new ArgumentException("diff context does not match; nothing changed");
            lines.RemoveRange(oldStart, expected.Count);
            lines.InsertRange(oldStart, replacement);
            offset += replacement.Count - expected.Count;
        }
        if (hunks == 0) throw new ArgumentException("no diff hunks found");
        return string.Join(newline, lines);
    }
}

// Structured batch commands (exec grant; shell items also need shell).
internal static class BatchService
{
    public static async Task<object> RunAsync(AppConfig config, ExecService exec,
        JsonElement root, bool shellAllowed)
    {
        if (!root.TryGetProperty("commands", out var commands) ||
            commands.ValueKind != JsonValueKind.Array ||
            commands.GetArrayLength() < 1 || commands.GetArrayLength() > 20)
            throw new ArgumentException("commands must be an array of 1 to 20 exec objects");
        bool stopOnError = WishlistJson.Bool(root, "stopOnError", true);
        var results = new List<object>();
        foreach (var command in commands.EnumerateArray())
        {
            SecurityService.GateText(config,
                (WishlistJson.Str(command, "command", 8192) ?? "") + " " +
                (WishlistJson.Str(command, "program", 512) ?? ""), "batch command");
            object result = await exec.RunAsync(config, command, shellAllowed);
            results.Add(result);
            bool ok = (bool)result.GetType().GetProperty("ok").GetValue(result);
            if (!ok && stopOnError) break;
        }
        AuditLog.Write($"EXEC batch count={results.Count}");
        return new { ok = true, count = results.Count, results = results.ToArray() };
    }
}

// Persistent shell sessions (shell grant): one cmd.exe per session,
// cwd/environment persist between runs, marker line detects the end
// of each command and carries its exit code. Killed on Stop/kill/
// rotation via CancelAll. Output tail-capped; audit counts only.
internal sealed class ShellSessions
{
    private const int MaxSessions = 4;
    private const int MaxOutputChars = 256 * 1024;

    private sealed class Session
    {
        public string Id;
        public Process Process;
        public readonly StringBuilder Buffer = new();
        public readonly object Gate = new();
        public readonly SemaphoreSlim RunGate = new(1, 1);
        public DateTimeOffset CreatedAt = DateTimeOffset.Now;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new();
    private AppConfig _config;

    public object Create(AppConfig config, JsonElement root)
    {
        _config = config;
        var approved = DirectPaths.FindRoot(config, WishlistJson.Str(root, "root", 128))
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        string workingDirectory = DirectPaths.Resolve(
            approved, WishlistJson.Str(root, "workingDirectory", 1024) ?? "");
        if (!Directory.Exists(workingDirectory))
            throw new ArgumentException("workingDirectory not found inside the approved root");
        lock (_gate)
        {
            if (_sessions.Count >= MaxSessions)
                throw new ArgumentException($"at most {MaxSessions} shell sessions");
        }
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Arguments = "/Q /K chcp 65001 >nul",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        var process = new Process { StartInfo = startInfo };
        process.Start();
        var session = new Session
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Process = process
        };
        _ = PumpAsync(process.StandardOutput, session);
        _ = PumpAsync(process.StandardError, session);
        lock (_gate) _sessions[session.Id] = session;
        AuditLog.Write($"SHELL session created id={session.Id} root={approved.Id}");
        return new { ok = true, id = session.Id, root = approved.Id };
    }

    private static async Task PumpAsync(StreamReader reader, Session session)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                lock (session.Gate)
                {
                    session.Buffer.Append(buffer, 0, read);
                    if (session.Buffer.Length > MaxOutputChars * 2)
                        session.Buffer.Remove(0, session.Buffer.Length - MaxOutputChars);
                }
            }
        }
        catch { }
    }

    public async Task<object> RunAsync(string id, JsonElement root)
    {
        Session session;
        lock (_gate) _sessions.TryGetValue(id, out session);
        if (session == null) throw new ArgumentException("shell session not found");
        string command = WishlistJson.Req(root, "command", 8192);
        if (_config != null) SecurityService.GateText(_config, command, "shell command");
        int timeout = WishlistJson.Int(root, "timeoutSeconds", 60, 1, 600);
        await session.RunGate.WaitAsync();
        try
        {
            if (session.Process.HasExited)
                throw new ArgumentException("shell session has exited; create a new one");
            string marker = "__MUSELINK_DONE_" + Guid.NewGuid().ToString("N")[..12] + "__";
            int startLength;
            lock (session.Gate) startLength = session.Buffer.Length;
            var stopwatch = Stopwatch.StartNew();
            await session.Process.StandardInput.WriteLineAsync(command);
            await session.Process.StandardInput.WriteLineAsync(
                $"echo {marker}:%ERRORLEVEL%");
            await session.Process.StandardInput.FlushAsync();

            string output = "";
            int exitCode = -1;
            bool timedOut = false;
            while (true)
            {
                lock (session.Gate)
                {
                    string all = session.Buffer.ToString();
                    string slice = all.Length > startLength ? all[startLength..] : "";
                    int markerAt = slice.IndexOf(marker + ":", StringComparison.Ordinal);
                    if (markerAt >= 0)
                    {
                        output = slice[..markerAt];
                        string tail = slice[(markerAt + marker.Length + 1)..];
                        var m = Regex.Match(tail, @"^-?\d+");
                        if (m.Success) exitCode = int.Parse(m.Value);
                        break;
                    }
                    output = slice;
                }
                if (stopwatch.Elapsed > TimeSpan.FromSeconds(timeout))
                {
                    timedOut = true;
                    break;
                }
                if (session.Process.HasExited) break;
                await Task.Delay(50);
            }
            // Strip the echoed command lines cmd may print back.
            output = output.Trim('\r', '\n');
            if (output.Length > MaxOutputChars) output = output[^MaxOutputChars..];
            AuditLog.Write($"SHELL run id={id} exit={exitCode} timedOut={timedOut} chars={output.Length}");
            return new
            {
                ok = !timedOut && exitCode == 0,
                id, exitCode, timedOut, output,
                durationMs = stopwatch.ElapsedMilliseconds
            };
        }
        finally { session.RunGate.Release(); }
    }

    public object List()
    {
        lock (_gate)
        {
            return new
            {
                ok = true,
                sessions = _sessions.Values.Select(s => new
                {
                    id = s.Id,
                    createdAt = s.CreatedAt.ToString("o"),
                    exited = s.Process.HasExited
                }).ToArray()
            };
        }
    }

    public object Close(string id)
    {
        Session session;
        lock (_gate)
        {
            _sessions.TryGetValue(id, out session);
            if (session != null) _sessions.Remove(id);
        }
        if (session == null) throw new ArgumentException("shell session not found");
        try { session.Process.Kill(entireProcessTree: true); } catch { }
        AuditLog.Write($"SHELL session closed id={id}");
        return new { ok = true, id };
    }

    public void CancelAll(string reason)
    {
        List<Session> snapshot;
        lock (_gate)
        {
            snapshot = _sessions.Values.ToList();
            _sessions.Clear();
        }
        foreach (var session in snapshot)
        {
            try { session.Process.Kill(entireProcessTree: true); } catch { }
        }
        if (snapshot.Count > 0)
            AuditLog.Write($"SHELL sessions cancelled reason={reason} count={snapshot.Count}");
    }
}

// Event feed (events grant): poll with a cursor. Window opened/
// closed/foreground from a 1s snapshot diff, file changes in approved
// roots via debounced FileSystemWatcher (only while the grant is
// live), job finished published by JobManager. Metadata only; audit
// never records titles or paths from events.
internal sealed class EventFeed
{
    private const int MaxEvents = 1000;
    private static readonly object Gate = new();
    private static readonly Queue<object> Events = new();
    private static long _seq;

    private readonly AppConfig _config;
    private readonly SessionManager _session;
    private System.Threading.Timer _timer;
    private Dictionary<string, (int Pid, string Title)> _windows = new();
    private string _foregroundKey = "";
    private bool _primed;
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Dictionary<string, DateTimeOffset> _fileDebounce = new();

    public EventFeed(AppConfig config, SessionManager session)
    {
        _config = config;
        _session = session;
    }

    public static void Publish(string type, object data)
    {
        lock (Gate)
        {
            long seq = ++_seq;
            Events.Enqueue(new
            {
                seq,
                at = DateTimeOffset.Now.ToString("o"),
                type,
                data
            });
            while (Events.Count > MaxEvents) Events.Dequeue();
        }
    }

    public void Start()
    {
        _timer ??= new System.Threading.Timer(_ => Tick(), null,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        StopWatchers("server-stop");
    }

    public void StopWatchers(string reason)
    {
        lock (_watchers)
        {
            foreach (var watcher in _watchers) watcher.Dispose();
            if (_watchers.Count > 0)
                AuditLog.Write($"EVENTS watchers stopped reason={reason} count={_watchers.Count}");
            _watchers.Clear();
        }
        _primed = false;
        _windows = new();
        _foregroundKey = "";
    }

    private void Tick()
    {
        try
        {
            if (!_session.EventsAllowed)
            {
                if (_primed) StopWatchers("grant-off");
                return;
            }
            EnsureWatchers();
            var snapshot = EyesService.Snapshot(out _, out _);
            var current = new Dictionary<string, (int Pid, string Title)>();
            string foregroundKey = "";
            foreach (var w in snapshot)
            {
                string key = $"{w.Pid}:{w.Hwnd.ToInt64()}";
                current[key] = (w.Pid, w.Title);
                if (w.Foreground) foregroundKey = key;
            }
            if (!_primed)
            {
                _primed = true;
                _windows = current;
                _foregroundKey = foregroundKey;
                return;
            }
            foreach (var (key, info) in current)
                if (!_windows.ContainsKey(key))
                    Publish("window.opened", new { pid = info.Pid, title = Cap(SecurityService.RedactTitle(_config, "", info.Title)) });
            foreach (var (key, info) in _windows)
                if (!current.ContainsKey(key))
                    Publish("window.closed", new { pid = info.Pid, title = Cap(SecurityService.RedactTitle(_config, "", info.Title)) });
            if (foregroundKey != _foregroundKey && current.TryGetValue(foregroundKey, out var fg))
                Publish("window.foreground", new { pid = fg.Pid, title = Cap(SecurityService.RedactTitle(_config, "", fg.Title)) });
            _windows = current;
            _foregroundKey = foregroundKey;
        }
        catch { /* feed must never crash the app */ }
    }

    private static string Cap(string text) =>
        text == null ? "" : text.Length <= 200 ? text : text[..200];

    private void EnsureWatchers()
    {
        lock (_watchers)
        {
            if (_watchers.Count > 0) return;
            foreach (var root in _config.ApprovedRoots)
            {
                try
                {
                    if (!Directory.Exists(root.Path)) continue;
                    var watcher = new FileSystemWatcher(root.Path)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName |
                            NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                        InternalBufferSize = 65536
                    };
                    string rootId = root.Id;
                    string rootPath = Path.GetFullPath(root.Path);
                    FileSystemEventHandler handler = (_, e) =>
                    {
                        string relative = Path.GetRelativePath(rootPath, e.FullPath)
                            .Replace('\\', '/');
                        if (relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) ||
                            relative.Contains("/.git/", StringComparison.OrdinalIgnoreCase))
                            return;
                        lock (_fileDebounce)
                        {
                            var now = DateTimeOffset.Now;
                            if (_fileDebounce.TryGetValue(relative, out var last) &&
                                now - last < TimeSpan.FromSeconds(2))
                                return;
                            _fileDebounce[relative] = now;
                            if (_fileDebounce.Count > 5000) _fileDebounce.Clear();
                        }
                        Publish("file.changed", new
                        {
                            root = rootId,
                            path = relative,
                            change = e.ChangeType.ToString().ToLowerInvariant()
                        });
                    };
                    watcher.Changed += handler;
                    watcher.Created += handler;
                    watcher.Deleted += handler;
                    watcher.Renamed += (_, e) => handler(null, e);
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch { /* one bad root must not kill the feed */ }
            }
            if (_watchers.Count > 0)
                AuditLog.Write($"EVENTS watchers started count={_watchers.Count}");
        }
    }

    public object Poll(string sinceText, string limitText)
    {
        long since = long.TryParse(sinceText, out long n) ? n : 0;
        int limit = int.TryParse(limitText, out int l) ? Math.Clamp(l, 1, 500) : 100;
        lock (Gate)
        {
            var events = Events
                .Where(e => (long)e.GetType().GetProperty("seq").GetValue(e) > since)
                .Take(limit).ToArray();
            AuditLog.Write($"EVENTS poll returned={events.Length}");
            return new { ok = true, cursor = _seq, events };
        }
    }
}

// Memory vault replica (vault grant): DPAPI current-user protected
// blobs in %APPDATA%\MuseLink\vault with a manifest of SHA-256
// hashes. Honest level: Windows DPAPI for this user account — not a
// passphrase, not end-to-end encryption. A replica/cache, never the
// only copy of anything.
internal static class VaultService
{
    public const long MaxVaultBytes = 50 * 1024 * 1024;
    private static readonly object Gate = new();

    private static string VaultDir =>
        Path.Combine(AppConfig.DataDirectory, "vault");

    private sealed class Entry
    {
        public string Name { get; set; } = "";
        public long Bytes { get; set; }
        public string Sha256 { get; set; } = "";
        public string StoredAt { get; set; } = "";
    }

    private static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 ||
            !Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._\-/]*$") ||
            name.Contains("..") || name.Contains("//"))
            throw new ArgumentException("vault name must be letters/digits/._-/ with no ..");
        return name;
    }

    private static string BlobPath(string name) => Path.Combine(VaultDir,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))
            .ToLowerInvariant() + ".dpapi");

    private static List<Entry> LoadManifest()
    {
        string path = Path.Combine(VaultDir, "manifest.json");
        if (!File.Exists(path)) return new List<Entry>();
        try
        {
            return JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path))
                ?? new List<Entry>();
        }
        catch { return new List<Entry>(); }
    }

    private static void SaveManifest(List<Entry> entries)
    {
        Directory.CreateDirectory(VaultDir);
        File.WriteAllText(Path.Combine(VaultDir, "manifest.json"),
            JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static object Put(string name, byte[] body)
    {
        name = ValidateName(name);
        if (body.Length > MaxVaultBytes)
            throw new ArgumentException("vault item exceeds the 50 MB cap");
        lock (Gate)
        {
            Directory.CreateDirectory(VaultDir);
            byte[] protectedBytes = System.Security.Cryptography.ProtectedData.Protect(
                body, null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            string blob = BlobPath(name);
            string temp = blob + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllBytes(temp, protectedBytes);
            File.Move(temp, blob, overwrite: true);
            string hash = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
            var entries = LoadManifest();
            entries.RemoveAll(e => e.Name == name);
            entries.Add(new Entry
            {
                Name = name, Bytes = body.Length, Sha256 = hash,
                StoredAt = DateTimeOffset.Now.ToString("o")
            });
            SaveManifest(entries);
            AuditLog.Write($"VAULT put bytes={body.Length}");
            return new { ok = true, name, bytes = body.Length, sha256 = hash, protection = "dpapi-current-user" };
        }
    }

    public static byte[] Get(string name)
    {
        name = ValidateName(name);
        lock (Gate)
        {
            string blob = BlobPath(name);
            if (!File.Exists(blob)) throw new ArgumentException("vault item not found");
            byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(
                File.ReadAllBytes(blob), null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            AuditLog.Write($"VAULT get bytes={plain.Length}");
            return plain;
        }
    }

    public static object List()
    {
        lock (Gate)
        {
            var entries = LoadManifest();
            AuditLog.Write($"VAULT list count={entries.Count}");
            return new
            {
                ok = true,
                protection = "dpapi-current-user",
                note = "replica/cache only, never the only copy; not passphrase or end-to-end encryption",
                items = entries.Select(e => new
                {
                    name = e.Name, bytes = e.Bytes,
                    sha256 = e.Sha256, storedAt = e.StoredAt
                }).ToArray()
            };
        }
    }
}

// Local file index (vault grant): metadata only (path/size/mtime/ext)
// for approved roots, stored under %APPDATA%\MuseLink\index.
internal static class IndexService
{
    private const int MaxEntries = 50000;

    private sealed class IndexEntry
    {
        public string Path { get; set; } = "";
        public long Bytes { get; set; }
        public string ModifiedUtc { get; set; } = "";
        public string Ext { get; set; } = "";
    }

    private static string IndexPath(string rootId) => Path.Combine(
        AppConfig.DataDirectory, "index",
        Regex.Replace(rootId ?? "", @"[^A-Za-z0-9._\-]", "_") + ".json");

    public static object Build(AppConfig config, JsonElement root)
    {
        var approved = DirectPaths.FindRoot(config, WishlistJson.Str(root, "root", 128))
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        string start = DirectPaths.Resolve(approved, WishlistJson.Str(root, "path", 1024) ?? "");
        if (!Directory.Exists(start)) throw new ArgumentException("path directory not found");
        string rootFull = Path.GetFullPath(approved.Path);
        var entries = new List<IndexEntry>();
        foreach (string file in SearchPatchService.Walk(start, MaxEntries))
        {
            try
            {
                var info = new FileInfo(file);
                entries.Add(new IndexEntry
                {
                    Path = Path.GetRelativePath(rootFull, file).Replace('\\', '/'),
                    Bytes = info.Length,
                    ModifiedUtc = info.LastWriteTimeUtc.ToString("o"),
                    Ext = info.Extension.ToLowerInvariant()
                });
            }
            catch { }
            if (entries.Count >= MaxEntries) break;
        }
        string path = IndexPath(approved.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            root = approved.Id,
            builtAt = DateTimeOffset.Now.ToString("o"),
            entries
        }));
        AuditLog.Write($"INDEX build root={approved.Id} entries={entries.Count}");
        return new
        {
            ok = true, root = approved.Id, entries = entries.Count,
            capped = entries.Count >= MaxEntries
        };
    }

    public static object Search(string rootId, string query)
    {
        if (string.IsNullOrWhiteSpace(rootId) || string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("root and q are required");
        string path = IndexPath(rootId);
        if (!File.Exists(path))
            throw new ArgumentException("no index for that root; POST /index/build first");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var entries = JsonSerializer.Deserialize<List<IndexEntry>>(
            doc.RootElement.GetProperty("entries").GetRawText()) ?? new();
        var matches = entries
            .Where(e => e.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(500)
            .Select(e => new { path = e.Path, bytes = e.Bytes, modifiedUtc = e.ModifiedUtc, ext = e.Ext })
            .ToArray();
        AuditLog.Write($"INDEX search matches={matches.Length}");
        return new { ok = true, root = rootId, count = matches.Length, matches };
    }
}
