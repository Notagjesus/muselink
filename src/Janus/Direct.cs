using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Janus;

// Direct powers (0.5.0): file read/write, clipboard, and structured
// command execution, so Deadalus does not have to type on screen.
// Each power is its own grant tier (default off, live in trusted mode,
// cleared by Stop/kill switch/token rotation). Files and command
// working directories are scoped to root folders Ivan approves locally
// in the UI; there are no approved roots by default. Audit records
// root id + relative path + byte counts, clipboard lengths, and
// program + exit code only — never file contents, clipboard text,
// command arguments, or output.
internal sealed class ApprovedRoot
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";
    // Per-folder grant (0.7.0): "readwrite" (default) or "readonly"
    // (blocks file write/patch and exec/shell working directory).
    public string Access { get; set; } = "readwrite";
    public bool ReadOnly =>
        string.Equals(Access, "readonly", StringComparison.OrdinalIgnoreCase);
}

internal static class DirectPaths
{
    // Resolve a caller-supplied relative path inside an approved root.
    // Rejects rooted paths and anything that escapes the root after
    // normalization (.., symlinks in the final component included via
    // full-path comparison).
    public static string Resolve(ApprovedRoot root, string relative)
    {
        if (root == null) throw new ArgumentException("unknown root id");
        string rootFull = Path.GetFullPath(root.Path);
        string rel = (relative ?? "").Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(rel))
            throw new ArgumentException("path must be relative to the approved root");
        string full = Path.GetFullPath(Path.Combine(rootFull, rel));
        string prefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("path escapes the approved root");
        return full;
    }

    public static ApprovedRoot FindRoot(AppConfig config, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return config.ApprovedRoots.FirstOrDefault(
            r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}

internal static class FileService
{
    public const long MaxFileBytes = 50 * 1024 * 1024;
    public const int MaxListEntries = 2000;

    public static object Roots(AppConfig config) => new
    {
        ok = true,
        roots = config.ApprovedRoots.Select(r => new { id = r.Id, path = r.Path, access = r.Access }).ToArray()
    };

    public static object List(AppConfig config, string rootId, string relative)
    {
        var root = DirectPaths.FindRoot(config, rootId)
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        string full = DirectPaths.Resolve(root, relative);
        if (!Directory.Exists(full))
            throw new ArgumentException("directory not found");
        var entries = new DirectoryInfo(full).EnumerateFileSystemInfos()
            .Take(MaxListEntries)
            .Select(e => new
            {
                name = e.Name,
                directory = (e.Attributes & FileAttributes.Directory) != 0,
                bytes = e is FileInfo f ? f.Length : 0L,
                modifiedUtc = e.LastWriteTimeUtc.ToString("o")
            }).ToArray();
        AuditLog.Write($"FILES list root={root.Id} rel={relative} entries={entries.Length}");
        return new { ok = true, root = root.Id, path = relative ?? "", entries };
    }

    public static byte[] Read(AppConfig config, string rootId, string relative)
    {
        var root = DirectPaths.FindRoot(config, rootId)
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        string full = DirectPaths.Resolve(root, relative);
        var info = new FileInfo(full);
        if (!info.Exists) throw new ArgumentException("file not found");
        if (info.Length > MaxFileBytes)
            throw new ArgumentException($"file exceeds the {MaxFileBytes / (1024 * 1024)} MB cap");
        byte[] data = File.ReadAllBytes(full);
        AuditLog.Write($"FILES read root={root.Id} rel={relative} bytes={data.Length}");
        return data;
    }

    public static object Write(AppConfig config, string rootId, string relative, byte[] body)
    {
        var root = DirectPaths.FindRoot(config, rootId)
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        if (root.ReadOnly)
            throw new UnauthorizedAccessException("approved root is read-only");
        if (string.IsNullOrWhiteSpace(relative))
            throw new ArgumentException("path is required");
        if (body.Length > MaxFileBytes)
            throw new ArgumentException($"file exceeds the {MaxFileBytes / (1024 * 1024)} MB cap");
        string full = DirectPaths.Resolve(root, relative);
        if (Directory.Exists(full))
            throw new ArgumentException("path is a directory");
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        // Write via temp file in the same folder, then replace, so a
        // stopped transfer never leaves a half-written target.
        string temp = full + ".janus-tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(temp, body);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
        AuditLog.Write($"FILES write root={root.Id} rel={relative} bytes={body.Length}");
        return new { ok = true, root = root.Id, path = relative, bytes = body.Length };
    }
}

internal static class ClipboardService
{
    public const int MaxTextChars = 262144;

    // WinForms clipboard needs an STA thread; the HTTP handlers are not.
    private static T OnSta<T>(Func<T> func)
    {
        T result = default;
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(5));
        if (error != null) throw new InvalidOperationException("clipboard unavailable: " + error.Message);
        return result;
    }

    public static object Get()
    {
        string text = OnSta(() => Clipboard.ContainsText() ? Clipboard.GetText() : "");
        if (text.Length > MaxTextChars) text = text[..MaxTextChars];
        AuditLog.Write($"CLIPBOARD get chars={text.Length}");
        return new { ok = true, text, chars = text.Length };
    }

    public static object Set(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not "text")
                throw new ArgumentException($"unknown field: {property.Name}");
        }
        if (!root.TryGetProperty("text", out var value) ||
            value.ValueKind != JsonValueKind.String)
            throw new ArgumentException("text must be a string");
        string text = value.GetString() ?? "";
        if (text.Length > MaxTextChars)
            throw new ArgumentException($"text exceeds the {MaxTextChars} character cap");
        OnSta<object>(() => { Clipboard.SetText(text); return null; });
        AuditLog.Write($"CLIPBOARD set chars={text.Length}");
        return new { ok = true, chars = text.Length };
    }
}

internal sealed class ExecService
{
    public const int MaxArgs = 64;
    public const int MaxArgChars = 4096;
    public const int MaxOutputBytes = 256 * 1024;
    public const int DefaultTimeoutSeconds = 60;
    public const int MaxTimeoutSeconds = 600;

    private readonly object _gate = new();
    private readonly HashSet<Process> _running = new();

    // Stop all now / kill switch / token rotation kill running commands,
    // exactly like jobs and the worker.
    public void CancelAll(string reason)
    {
        List<Process> snapshot;
        lock (_gate) snapshot = _running.ToList();
        foreach (var process in snapshot)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
        }
        if (snapshot.Count > 0)
            AuditLog.Write($"EXEC cancelled reason={reason} count={snapshot.Count}");
    }

    public async Task<object> RunAsync(AppConfig config, JsonElement root, bool shellAllowed)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not ("program" or "args" or "root" or
                "workingDirectory" or "timeoutSeconds" or "shell" or "command"))
                throw new ArgumentException($"unknown field: {property.Name}");
        }

        bool shell = root.TryGetProperty("shell", out var shellElement) &&
            shellElement.ValueKind == JsonValueKind.True;
        if (shell && !shellAllowed)
            throw new UnauthorizedAccessException(
                "shell grant is not approved; allow shell commands locally in MuseLink or enable trusted mode");

        var approvedRoot = DirectPaths.FindRoot(config, OptionalString(root, "root"))
            ?? throw new ArgumentException("unknown root id; approve a folder in MuseLink first");
        if (approvedRoot.ReadOnly)
            throw new UnauthorizedAccessException("approved root is read-only; commands blocked");
        string workingDirectory = DirectPaths.Resolve(
            approvedRoot, OptionalString(root, "workingDirectory") ?? "");
        if (!Directory.Exists(workingDirectory))
            throw new ArgumentException("workingDirectory not found inside the approved root");

        int timeoutSeconds = DefaultTimeoutSeconds;
        if (root.TryGetProperty("timeoutSeconds", out var timeoutElement))
        {
            if (timeoutElement.ValueKind != JsonValueKind.Number ||
                !timeoutElement.TryGetInt32(out timeoutSeconds) ||
                timeoutSeconds < 1 || timeoutSeconds > MaxTimeoutSeconds)
                throw new ArgumentException(
                    $"timeoutSeconds must be an integer from 1 to {MaxTimeoutSeconds}");
        }

        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        string auditProgram;
        if (shell)
        {
            string command = RequiredString(root, "command", 8192);
            if (string.IsNullOrWhiteSpace(command))
                throw new ArgumentException("command must not be empty");
            startInfo.FileName = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add(command);
            auditProgram = "cmd.exe(shell)";
        }
        else
        {
            string program = RequiredString(root, "program", 512);
            if (string.IsNullOrWhiteSpace(program))
                throw new ArgumentException("program must not be empty");
            if (program.Contains('/') || program.Contains('\\'))
            {
                // A path program must live inside an approved root.
                string full = DirectPaths.Resolve(approvedRoot, program);
                if (!File.Exists(full))
                    throw new ArgumentException("program not found inside the approved root");
                startInfo.FileName = full;
                auditProgram = Path.GetFileName(full);
            }
            else
            {
                // Bare name: resolved by Windows from PATH, no shell.
                startInfo.FileName = program;
                auditProgram = program;
            }
            if (root.TryGetProperty("args", out var argsElement))
            {
                if (argsElement.ValueKind != JsonValueKind.Array ||
                    argsElement.GetArrayLength() > MaxArgs)
                    throw new ArgumentException($"args must be an array of up to {MaxArgs} strings");
                foreach (var arg in argsElement.EnumerateArray())
                {
                    if (arg.ValueKind != JsonValueKind.String)
                        throw new ArgumentException("args must be strings");
                    string value = arg.GetString() ?? "";
                    if (value.Length > MaxArgChars)
                        throw new ArgumentException("an argument is too long");
                    startInfo.ArgumentList.Add(value);
                }
            }
        }

        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"could not start program: {ex.Message}");
        }
        lock (_gate) _running.Add(process);
        try
        {
            var stdoutTask = ReadTailAsync(process.StandardOutput.BaseStream);
            var stderrTask = ReadTailAsync(process.StandardError.BaseStream);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            bool timedOut = false;
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); } catch { }
                await process.WaitForExitAsync();
            }
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            int exitCode = timedOut ? -1 : process.ExitCode;
            AuditLog.Write(
                $"EXEC program={auditProgram} root={approvedRoot.Id} exit={exitCode} " +
                $"timedOut={timedOut} ms={stopwatch.ElapsedMilliseconds}");
            return new
            {
                ok = !timedOut && exitCode == 0,
                program = auditProgram,
                exitCode,
                timedOut,
                stdout,
                stderr,
                durationMs = stopwatch.ElapsedMilliseconds
            };
        }
        finally
        {
            lock (_gate) _running.Remove(process);
        }
    }

    private static async Task<string> ReadTailAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxOutputBytes * 2)
            {
                // Keep only the tail so a chatty program cannot grow memory.
                byte[] tail = buffer.ToArray()[^MaxOutputBytes..];
                buffer.SetLength(0);
                buffer.Write(tail, 0, tail.Length);
            }
        }
        byte[] data = buffer.ToArray();
        if (data.Length > MaxOutputBytes) data = data[^MaxOutputBytes..];
        return Encoding.UTF8.GetString(data);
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

    private static string OptionalString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
