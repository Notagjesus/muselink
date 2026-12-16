using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Janus;

// Phase 1.5/1.6: capability detection and approval-gated build/render,
// download, and run jobs.
// Jobs are allowlisted toolchains with structured options only. There is
// deliberately no raw shell string anywhere in this file: every process is
// started with ProcessStartInfo.ArgumentList and UseShellExecute=false.

internal sealed record ToolInfo(string Name, bool Found, string Path, string Version);

internal static class Capabilities
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(6);

    public static object Detect()
    {
        var tools = new List<ToolInfo>
        {
            Probe("dotnet", FindOnPath("dotnet.exe"), "--version"),
            ProbeMsBuild(),
            Probe("godot", FindGodot(), "--version"),
            ProbeUnity(),
            Probe("blender", FindBlender(), "--version"),
            Probe("git", FindOnPath("git.exe"), "--version"),
            Probe("python", FindOnPath("python.exe") ?? FindOnPath("py.exe"), "--version"),
        };
        return new
        {
            ok = true,
            service = "MuseLink",
            version = Program.Version,
            sandboxRoot = JobManager.SandboxRoot,
            jobTypes = JobManager.AllowedTypes,
            limits = new
            {
                maxUploadBytes = JobManager.MaxUploadBytes,
                maxDownloadBytes = JobManager.MaxDownloadBytes,
                defaultTimeoutMinutes = JobManager.DefaultTimeoutMinutes,
                maxTimeoutMinutes = JobManager.MaxTimeoutMinutes,
                maxConcurrentJobs = JobManager.MaxConcurrentJobs,
                outputCapBytes = JobManager.OutputCapBytes,
                network = "off by default where enforceable; see README limits"
            },
            tools = tools.Select(t => new { name = t.Name, found = t.Found, path = t.Path, version = t.Version })
        };
    }

    internal static string FindOnPath(string exe)
    {
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathVar.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string FirstExisting(params string[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c));

    private static string ScanForExe(string root, string exe, int maxDepth = 3)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((root, 0));
            string best = null;
            while (queue.Count > 0)
            {
                var (dir, depth) = queue.Dequeue();
                string candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) best = candidate; // keep scanning: later = newer version folders sort last-ish
                if (depth >= maxDepth) continue;
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    try { queue.Enqueue((sub, depth + 1)); } catch { }
                }
            }
            return best;
        }
        catch { return null; }
    }

    internal static string FindBlender() =>
        FindOnPath("blender.exe") ??
        ScanForExe(@"C:\Program Files\Blender Foundation", "blender.exe", 2);

    internal static string FindGodot() =>
        FindOnPath("godot.exe") ?? FindOnPath("Godot.exe") ??
        ScanForExe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "Godot.exe", 2);

    internal static string FindUnity()
    {
        string hubEditors = @"C:\Program Files\Unity\Hub\Editor";
        string fromHub = ScanForExe(hubEditors, Path.Combine("Editor", "Unity.exe"), 1);
        if (fromHub != null) return fromHub;
        // ScanForExe joins exe name directly; Unity nests it under Editor\.
        try
        {
            if (Directory.Exists(hubEditors))
            {
                foreach (string versionDir in Directory.EnumerateDirectories(hubEditors).OrderBy(d => d))
                {
                    string candidate = Path.Combine(versionDir, "Editor", "Unity.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { }
        return FindOnPath("Unity.exe") ?? FirstExisting(@"C:\Program Files\Unity\Editor\Unity.exe");
    }

    private static ToolInfo ProbeUnity()
    {
        string path = FindUnity();
        if (path == null) return new ToolInfo("unity", false, null, null);
        // Do not launch the editor for a version probe (licence seat / slow).
        string version = null;
        try { version = FileVersionInfo.GetVersionInfo(path).ProductVersion; } catch { }
        return new ToolInfo("unity", true, path, version);
    }

    private static ToolInfo ProbeMsBuild()
    {
        string vswhere = FirstExisting(
            @"C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe",
            @"C:\Program Files\Microsoft Visual Studio\Installer\vswhere.exe");
        if (vswhere != null)
        {
            string installPath = RunProbe(vswhere,
                "-latest", "-products", "*", "-requires", "Microsoft.Component.MSBuild",
                "-property", "installationPath");
            if (!string.IsNullOrWhiteSpace(installPath))
            {
                string msbuild = Path.Combine(installPath.Trim(), "MSBuild", "Current", "Bin", "MSBuild.exe");
                if (File.Exists(msbuild))
                    return Probe("msbuild", msbuild, "-version", "-nologo");
            }
        }
        return Probe("msbuild", FindOnPath("MSBuild.exe"), "-version", "-nologo");
    }

    private static ToolInfo Probe(string name, string path, params string[] versionArgs)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return new ToolInfo(name, false, null, null);
        string version = RunProbe(path, versionArgs);
        if (version != null)
        {
            version = version.Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0);
            if (version != null && version.Length > 120) version = version[..120];
        }
        return new ToolInfo(name, true, path, version);
    }

    // Fixed allowlisted probes only. Arguments are compile-time constants
    // chosen by MuseLink, never supplied by the caller.
    private static string RunProbe(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process == null) return null;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)ProbeTimeout.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            string text = stdout.GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(text)) text = stderr.GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch { return null; }
    }
}

internal sealed class Job
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string State { get; set; } = "staged"; // staged|running|succeeded|failed|cancelled|timed-out
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int? ExitCode { get; set; }
    public int TimeoutMinutes { get; set; } = JobManager.DefaultTimeoutMinutes;
    public bool Network { get; set; }
    public Dictionary<string, string> Options { get; set; } = new();
    public List<string> RunArgs { get; set; } = new();
    public string StdoutTail { get; set; } = "";
    public string StderrTail { get; set; } = "";
    public string Error { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Process Process { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CancellationTokenSource Cancellation { get; set; }

    public string Root => Path.Combine(JobManager.SandboxRoot, Id);
    public string Workspace => Path.Combine(Root, "workspace");
    public string ArtifactsDir => Path.Combine(Root, "artifacts");

    // Never echo a download URL query string back (it may carry a signed
    // token); scheme, host and path are enough to identify the job.
    private Dictionary<string, string> SanitizedOptions()
    {
        var copy = new Dictionary<string, string>(Options);
        if (Type == "download" && copy.TryGetValue("url", out string url) &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri))
            copy["url"] = uri.GetLeftPart(UriPartial.Path);
        return copy;
    }

    public object ToDto() => new
    {
        ok = true,
        id = Id,
        type = Type,
        state = State,
        createdAt = CreatedAt.ToString("o"),
        startedAt = StartedAt?.ToString("o"),
        finishedAt = FinishedAt?.ToString("o"),
        exitCode = ExitCode,
        timeoutMinutes = TimeoutMinutes,
        network = Network,
        options = SanitizedOptions(),
        args = Type == "run" ? RunArgs : null,
        stdout = StdoutTail,
        stderr = StderrTail,
        error = Error,
        artifacts = JobManager.ListArtifacts(this)
    };
}

internal sealed class JobManager
{
    public const long MaxUploadBytes = 50L * 1024 * 1024;
    public const long MaxExtractedBytes = 200L * 1024 * 1024;
    public const long MaxArtifactBytes = 500L * 1024 * 1024;
    public const long MaxDownloadBytes = 500L * 1024 * 1024;
    public const int DefaultTimeoutMinutes = 10;
    public const int MaxTimeoutMinutes = 30;
    public const int MaxConcurrentJobs = 2;
    public const int OutputCapBytes = 256 * 1024;

    public static readonly string[] AllowedTypes =
        { "dotnet-build", "dotnet-test", "blender-render", "godot-export", "unity-build",
          "download", "run" };

    public static string SandboxRoot =>
        Path.Combine(AppConfig.DataDirectory, "jobs");

    private readonly object _gate = new();
    private readonly Dictionary<string, Job> _jobs = new();
    private readonly SessionManager _session;

    public JobManager(SessionManager session)
    {
        _session = session;
        Directory.CreateDirectory(SandboxRoot);
    }

    public Job Create(JsonElement root)
    {
        string type = GetString(root, "type");
        if (!AllowedTypes.Contains(type))
            throw new ArgumentException($"type must be one of: {string.Join(", ", AllowedTypes)}");

        var job = new Job
        {
            Id = Guid.NewGuid().ToString("N")[..16],
            Type = type,
            TimeoutMinutes = GetInt(root, "timeoutMinutes", DefaultTimeoutMinutes, 1, MaxTimeoutMinutes),
            Network = GetBool(root, "network", false)
        };

        // Structured, per-type options only. Unknown fields are rejected so
        // nothing unreviewed can reach a command line.
        var allowed = type switch
        {
            "dotnet-build" or "dotnet-test" => new[] { "project", "configuration" },
            "blender-render" => new[] { "script", "blendFile", "output", "frame" },
            "godot-export" => new[] { "preset", "output", "projectDir" },
            "unity-build" => new[] { "buildTarget", "executeMethod", "output", "projectDir" },
            "download" => new[] { "url", "filename", "sha256" },
            "run" => new[] { "executable" },
            _ => Array.Empty<string>()
        };
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is "type" or "timeoutMinutes" or "network") continue;
            if (property.Name == "args" && type == "run")
            {
                if (property.Value.ValueKind != JsonValueKind.Array ||
                    property.Value.GetArrayLength() > 32)
                    throw new ArgumentException("args must be an array of up to 32 strings");
                foreach (var item in property.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new ArgumentException("args must be strings");
                    string arg = item.GetString() ?? "";
                    if (arg.Length > 500 || arg.Contains('\0'))
                        throw new ArgumentException("an arg is too long or invalid");
                    job.RunArgs.Add(arg);
                }
                continue;
            }
            if (!allowed.Contains(property.Name))
                throw new ArgumentException($"option '{property.Name}' is not allowed for {type}");
            if (property.Value.ValueKind != JsonValueKind.String)
                throw new ArgumentException($"option '{property.Name}' must be a string");
            string value = property.Value.GetString() ?? "";
            if (value.Length > (property.Name == "url" ? 2048 : 300))
                throw new ArgumentException($"option '{property.Name}' is too long");
            job.Options[property.Name] = value;
        }
        ValidateOptions(job);

        Directory.CreateDirectory(job.Workspace);
        Directory.CreateDirectory(job.ArtifactsDir);
        lock (_gate) _jobs[job.Id] = job;
        AuditLog.Write($"JOB created id={job.Id} type={job.Type} timeoutMin={job.TimeoutMinutes} network={job.Network}");
        return job;
    }

    private static void ValidateOptions(Job job)
    {
        string Opt(string name) => job.Options.TryGetValue(name, out var v) ? v : null;
        switch (job.Type)
        {
            case "dotnet-build":
            case "dotnet-test":
            {
                string project = Opt("project");
                if (project != null)
                {
                    RequireRelativePath(project, "project");
                    if (!project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
                        !project.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("project must be a relative .csproj or .sln path inside the job workspace");
                }
                string config = Opt("configuration") ?? "Release";
                if (config is not ("Debug" or "Release"))
                    throw new ArgumentException("configuration must be Debug or Release");
                job.Options["configuration"] = config;
                break;
            }
            case "blender-render":
            {
                string script = Opt("script");
                string blend = Opt("blendFile");
                if (script == null && blend == null)
                    throw new ArgumentException("blender-render needs script (.py) or blendFile (.blend)");
                if (script != null)
                {
                    RequireRelativePath(script, "script");
                    if (!script.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("script must be a relative .py path");
                }
                if (blend != null)
                {
                    RequireRelativePath(blend, "blendFile");
                    if (!blend.EndsWith(".blend", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("blendFile must be a relative .blend path");
                }
                string output = Opt("output") ?? "render.png";
                RequireRelativePath(output, "output");
                job.Options["output"] = output;
                string frame = Opt("frame");
                if (frame != null && !Regex.IsMatch(frame, "^[0-9]{1,6}$"))
                    throw new ArgumentException("frame must be a non-negative integer");
                break;
            }
            case "godot-export":
            {
                string preset = Opt("preset") ?? throw new ArgumentException("godot-export needs preset");
                if (!Regex.IsMatch(preset, "^[A-Za-z0-9 _\\-\\.]{1,64}$"))
                    throw new ArgumentException("preset has unsupported characters");
                string output = Opt("output") ?? throw new ArgumentException("godot-export needs output");
                RequireRelativePath(output, "output");
                string projectDir = Opt("projectDir") ?? ".";
                RequireRelativePath(projectDir, "projectDir", allowDot: true);
                job.Options["projectDir"] = projectDir;
                break;
            }
            case "download":
            {
                string url = Opt("url") ?? throw new ArgumentException("download needs url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host) ||
                    !string.IsNullOrEmpty(uri.UserInfo))
                    throw new ArgumentException("url must be an absolute https URL without credentials");
                string filename = Opt("filename");
                if (string.IsNullOrWhiteSpace(filename))
                {
                    filename = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                    if (string.IsNullOrWhiteSpace(filename)) filename = "download.bin";
                }
                RequireRelativePath(filename, "filename");
                job.Options["filename"] = filename;
                string sha = Opt("sha256");
                if (sha != null)
                {
                    if (!Regex.IsMatch(sha, "^[0-9a-fA-F]{64}$"))
                        throw new ArgumentException("sha256 must be 64 hex characters");
                    job.Options["sha256"] = sha.ToLowerInvariant();
                }
                job.Network = true;
                break;
            }
            case "run":
            {
                string exe = Opt("executable") ?? throw new ArgumentException("run needs executable");
                ResolveRunExecutable(exe); // validates sandbox containment
                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("executable must be a .exe inside the MuseLink jobs sandbox");
                break;
            }
            case "unity-build":
            {
                string target = Opt("buildTarget") ?? "StandaloneWindows64";
                if (!Regex.IsMatch(target, "^[A-Za-z0-9]{1,40}$"))
                    throw new ArgumentException("buildTarget has unsupported characters");
                job.Options["buildTarget"] = target;
                string method = Opt("executeMethod");
                if (method != null && !Regex.IsMatch(method, "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*)+$"))
                    throw new ArgumentException("executeMethod must be a dotted method name");
                string output = Opt("output");
                if (output != null) RequireRelativePath(output, "output");
                string projectDir = Opt("projectDir") ?? ".";
                RequireRelativePath(projectDir, "projectDir", allowDot: true);
                job.Options["projectDir"] = projectDir;
                break;
            }
        }
    }

    private static void RequireRelativePath(string path, string name, bool allowDot = false)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
            path.Contains(':') || path.Split('/', '\\').Contains(".."))
            throw new ArgumentException($"{name} must be a relative path inside the job workspace");
        if (!allowDot && path.Trim() == ".")
            throw new ArgumentException($"{name} must name a file inside the job workspace");
    }

    public Job Get(string id)
    {
        lock (_gate) return _jobs.TryGetValue(id, out var job) ? job : null;
    }

    public void Upload(Job job, string fileName, byte[] body)
    {
        if (job.State != "staged")
            throw new ArgumentException("files can only be uploaded while the job is staged");
        if (body.Length > MaxUploadBytes)
            throw new ArgumentException("upload exceeds 50 MB cap");
        RequireRelativePath(fileName, "filename");

        if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ExtractZip(job, body);
            AuditLog.Write($"JOB upload id={job.Id} kind=zip bytes={body.Length}");
            return;
        }

        string destination = SafeJoin(job.Workspace, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        File.WriteAllBytes(destination, body);
        AuditLog.Write($"JOB upload id={job.Id} kind=file bytes={body.Length}");
    }

    private static void ExtractZip(Job job, byte[] body)
    {
        using var stream = new MemoryStream(body);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count > 5000)
            throw new ArgumentException("zip has too many entries");
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            total += entry.Length;
            if (total > MaxExtractedBytes)
                throw new ArgumentException("zip expands beyond 200 MB cap");
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry
            string destination = SafeJoin(job.Workspace, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using var input = entry.Open();
            using var output = File.Create(destination);
            input.CopyTo(output);
        }
    }

    // Join a caller-supplied relative path under a root, rejecting traversal.
    internal static string SafeJoin(string root, string relative)
    {
        string fullRoot = Path.GetFullPath(root);
        string combined = Path.GetFullPath(Path.Combine(fullRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(combined, fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("path escapes the job sandbox");
        return combined;
    }

    // A run job may only launch a .exe that already lives inside the
    // MuseLink jobs sandbox. Relative paths are relative to the sandbox
    // root, e.g. "<buildJobId>/artifacts/App.exe". No system paths.
    internal static string ResolveRunExecutable(string executable)
    {
        string fullRoot = Path.GetFullPath(SandboxRoot);
        string combined = Path.IsPathRooted(executable)
            ? Path.GetFullPath(executable)
            : Path.GetFullPath(Path.Combine(fullRoot,
                executable.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(fullRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("executable must resolve inside the MuseLink jobs sandbox");
        return combined;
    }

    public static string[] ListArtifacts(Job job)
    {
        try
        {
            if (!Directory.Exists(job.ArtifactsDir)) return Array.Empty<string>();
            return Directory.EnumerateFiles(job.ArtifactsDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(job.ArtifactsDir, f).Replace('\\', '/'))
                .OrderBy(f => f)
                .Take(500)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    public byte[] ReadArtifact(Job job, string name)
    {
        string path = SafeJoin(job.ArtifactsDir, name);
        if (!File.Exists(path)) return null;
        var info = new FileInfo(path);
        if (info.Length > MaxArtifactBytes)
            throw new ArgumentException("artifact exceeds 500 MB download cap");
        return File.ReadAllBytes(path);
    }

    public Job Start(Job job)
    {
        lock (_gate)
        {
            if (job.State != "staged")
                throw new ArgumentException($"job is {job.State}, only staged jobs can start");
            int running = _jobs.Values.Count(j => j.State == "running");
            if (running >= MaxConcurrentJobs)
                throw new ArgumentException("too many jobs already running");
            job.State = "running";
            job.StartedAt = DateTimeOffset.Now;
            job.Cancellation = new CancellationTokenSource();
        }
        AuditLog.Write($"JOB started id={job.Id} type={job.Type}");
        _ = Task.Run(() => RunJob(job));
        return job;
    }

    public Job Cancel(Job job, string reason)
    {
        lock (_gate)
        {
            if (job.State == "staged")
            {
                job.State = "cancelled";
                job.FinishedAt = DateTimeOffset.Now;
            }
        }
        try { job.Cancellation?.Cancel(); } catch { }
        try
        {
            if (job.Process != null && !job.Process.HasExited)
                job.Process.Kill(entireProcessTree: true);
        }
        catch { }
        AuditLog.Write($"JOB cancel-requested id={job.Id} reason={reason}");
        return job;
    }

    public void CancelAll(string reason)
    {
        List<Job> active;
        lock (_gate) active = _jobs.Values.Where(j => j.State is "running" or "staged").ToList();
        foreach (var job in active) Cancel(job, reason);
    }

    private (string Exe, List<string> Args, string WorkingDir) BuildCommand(Job job)
    {
        string Opt(string name) => job.Options.TryGetValue(name, out var v) ? v : null;
        switch (job.Type)
        {
            case "dotnet-build":
            case "dotnet-test":
            {
                string exe = Capabilities.FindOnPath("dotnet.exe")
                    ?? throw new InvalidOperationException("dotnet SDK not found on PATH");
                var args = new List<string> { job.Type == "dotnet-build" ? "build" : "test" };
                string project = Opt("project");
                if (project != null) args.Add(SafeJoin(job.Workspace, project));
                args.Add("-c"); args.Add(Opt("configuration") ?? "Release");
                args.Add("--nologo");
                if (!job.Network) args.Add("--no-restore");
                if (job.Type == "dotnet-build")
                {
                    args.Add("-o"); args.Add(job.ArtifactsDir);
                }
                return (exe, args, job.Workspace);
            }
            case "blender-render":
            {
                string exe = Capabilities.FindBlender()
                    ?? throw new InvalidOperationException("Blender not found");
                string output = SafeJoin(job.ArtifactsDir, Opt("output") ?? "render.png");
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                var args = new List<string> { "--background", "--factory-startup", "--python-exit-code", "1" };
                string blend = Opt("blendFile");
                string script = Opt("script");
                if (blend != null) args.Add(SafeJoin(job.Workspace, blend));
                if (script != null)
                {
                    args.Add("--python");
                    args.Add(SafeJoin(job.Workspace, script));
                    args.Add("--");
                    args.Add("--output");
                    args.Add(output);
                }
                else
                {
                    args.Add("-o");
                    args.Add(Path.Combine(Path.GetDirectoryName(output),
                        Path.GetFileNameWithoutExtension(output) + "_####"));
                    args.Add("-F"); args.Add("PNG");
                    args.Add("-f"); args.Add(Opt("frame") ?? "1");
                }
                return (exe, args, job.Workspace);
            }
            case "godot-export":
            {
                string exe = Capabilities.FindGodot()
                    ?? throw new InvalidOperationException("Godot not found");
                string projectDir = SafeJoin(job.Workspace, Opt("projectDir") ?? ".");
                string output = SafeJoin(job.ArtifactsDir, Opt("output"));
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                var args = new List<string>
                {
                    "--headless", "--path", projectDir,
                    "--export-release", Opt("preset"), output
                };
                return (exe, args, job.Workspace);
            }
            case "unity-build":
            {
                string exe = Capabilities.FindUnity()
                    ?? throw new InvalidOperationException("Unity editor not found");
                string projectDir = SafeJoin(job.Workspace, Opt("projectDir") ?? ".");
                var args = new List<string>
                {
                    "-batchmode", "-nographics", "-quit",
                    "-projectPath", projectDir,
                    "-buildTarget", Opt("buildTarget") ?? "StandaloneWindows64",
                    "-logFile", Path.Combine(job.ArtifactsDir, "unity.log")
                };
                string method = Opt("executeMethod");
                if (method != null)
                {
                    args.Add("-executeMethod");
                    args.Add(method);
                }
                return (exe, args, job.Workspace);
            }
            case "run":
            {
                string exe = ResolveRunExecutable(Opt("executable"));
                if (!File.Exists(exe))
                    throw new InvalidOperationException("executable not found in the jobs sandbox");
                return (exe, new List<string>(job.RunArgs), Path.GetDirectoryName(exe));
            }
            default:
                throw new InvalidOperationException("unsupported job type");
        }
    }

    private async Task RunJob(Job job)
    {
        var stdout = new CappedBuffer(OutputCapBytes);
        var stderr = new CappedBuffer(OutputCapBytes);
        try
        {
            if (job.Type == "download")
            {
                await RunDownload(job);
                return;
            }
            var (exe, args, workingDir) = BuildCommand(job);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            // Network off by default where enforceable. There is no true
            // network sandbox without firewall/AppContainer rules, so this
            // is best-effort: no package restore for dotnet, telemetry off,
            // and proxy variables pointed at a dead local port so tools
            // that honour them cannot reach out. Documented in README.
            psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            psi.Environment["DOTNET_NOLOGO"] = "1";
            psi.Environment["JANUS_JOB_ID"] = job.Id;
            psi.Environment["MUSELINK_JOB_ID"] = job.Id;
            psi.Environment["JANUS_ARTIFACTS"] = job.ArtifactsDir;
            psi.Environment["MUSELINK_ARTIFACTS"] = job.ArtifactsDir;
            if (!job.Network)
            {
                psi.Environment["HTTP_PROXY"] = "http://127.0.0.1:9";
                psi.Environment["HTTPS_PROXY"] = "http://127.0.0.1:9";
                psi.Environment["http_proxy"] = "http://127.0.0.1:9";
                psi.Environment["https_proxy"] = "http://127.0.0.1:9";
                psi.Environment["NO_PROXY"] = "";
            }

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("process failed to start");
            job.Process = process;

            var outTask = Pump(process.StandardOutput, stdout);
            var errTask = Pump(process.StandardError, stderr);

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(job.TimeoutMinutes));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                timeout.Token, job.Cancellation.Token);

            bool timedOut = false;
            bool grantLost = false;
            while (!process.HasExited)
            {
                if (linked.IsCancellationRequested)
                {
                    timedOut = timeout.IsCancellationRequested && !job.Cancellation.IsCancellationRequested;
                    try { process.Kill(entireProcessTree: true); } catch { }
                    break;
                }
                bool grantOk = job.Type == "run" ? _session.RunAllowed : _session.BuildAllowed;
                if (!grantOk)
                {
                    grantLost = true;
                    try { process.Kill(entireProcessTree: true); } catch { }
                    break;
                }
                await Task.Delay(500);
            }
            await process.WaitForExitAsync();
            await Task.WhenAll(outTask, errTask);

            job.ExitCode = process.ExitCode;
            job.StdoutTail = stdout.ToString();
            job.StderrTail = stderr.ToString();
            job.FinishedAt = DateTimeOffset.Now;
            job.State = timedOut ? "timed-out"
                : (grantLost || job.Cancellation.IsCancellationRequested) ? "cancelled"
                : process.ExitCode == 0 ? "succeeded" : "failed";
            if (grantLost) job.Error = "job grant expired or was stopped";
            AuditLog.Write($"JOB finished id={job.Id} state={job.State} exit={job.ExitCode}");
            EventFeed.Publish("job.finished", new { jobId = job.Id, jobType = job.Type, state = job.State, exitCode = job.ExitCode });
        }
        catch (Exception ex)
        {
            job.State = "failed";
            job.Error = ex is ArgumentException or InvalidOperationException ? ex.Message : "job failed to run";
            job.StdoutTail = stdout.ToString();
            job.StderrTail = stderr.ToString();
            job.FinishedAt = DateTimeOffset.Now;
            AuditLog.Write($"JOB finished id={job.Id} state=failed type={ex.GetType().Name}");
            EventFeed.Publish("job.finished", new { jobId = job.Id, jobType = job.Type, state = job.State, exitCode = job.ExitCode });
        }
        finally
        {
            job.Process = null;
        }
    }

    private async Task RunDownload(Job job)
    {
        string url = job.Options["url"];
        var uri = new Uri(url);
        string filename = job.Options["filename"];
        string destination = SafeJoin(job.ArtifactsDir, filename);
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        string partial = destination + ".part";
        long total = 0;
        string actualSha = null;
        try
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 5
            };
            using var client = new HttpClient(handler);
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"MuseLink/{Program.Version}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(job.TimeoutMinutes));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                timeout.Token, job.Cancellation.Token);
            using var response = await client.GetAsync(uri,
                HttpCompletionOption.ResponseHeadersRead, linked.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long declared &&
                declared > MaxDownloadBytes)
                throw new InvalidOperationException("download exceeds 500 MB cap");

            using var sha = SHA256.Create();
            await using (var input = await response.Content.ReadAsStreamAsync(linked.Token))
            await using (var output = File.Create(partial))
            {
                var buffer = new byte[65536];
                int read;
                while ((read = await input.ReadAsync(buffer, linked.Token)) > 0)
                {
                    total += read;
                    if (total > MaxDownloadBytes)
                        throw new InvalidOperationException("download exceeds 500 MB cap");
                    if (!_session.DownloadAllowed)
                        throw new OperationCanceledException("download grant stopped");
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    await output.WriteAsync(buffer.AsMemory(0, read), linked.Token);
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            actualSha = Convert.ToHexString(sha.Hash).ToLowerInvariant();

            string expected = job.Options.TryGetValue("sha256", out var e) ? e : null;
            if (expected != null && !string.Equals(expected, actualSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("sha256 mismatch; download discarded");

            File.Move(partial, destination, overwrite: true);
            job.ExitCode = 0;
            job.State = "succeeded";
            job.StdoutTail = $"downloaded {total} bytes sha256={actualSha}";
            AuditLog.Write($"JOB download id={job.Id} host={uri.Host} bytes={total} sha256Verified={expected != null}");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            bool cancelled = job.Cancellation.IsCancellationRequested ||
                             !_session.DownloadAllowed;
            job.State = cancelled ? "cancelled" : "failed";
            job.Error = ex is ArgumentException or InvalidOperationException
                ? ex.Message
                : cancelled ? "download cancelled" : "download failed";
            AuditLog.Write($"JOB download id={job.Id} host={uri.Host} bytes={total} state={job.State} type={ex.GetType().Name}");
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            AuditLog.Write($"JOB finished id={job.Id} state={job.State} exit={job.ExitCode}");
            EventFeed.Publish("job.finished", new { jobId = job.Id, jobType = job.Type, state = job.State, exitCode = job.ExitCode });
        }
    }

    private static async Task Pump(StreamReader reader, CappedBuffer buffer)
    {
        var chunk = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(chunk, 0, chunk.Length)) > 0)
            buffer.Append(chunk, read);
    }

    private sealed class CappedBuffer
    {
        private readonly int _cap;
        private readonly StringBuilder _builder = new();
        private readonly object _gate = new();
        public CappedBuffer(int cap) => _cap = cap;
        public void Append(char[] chunk, int count)
        {
            lock (_gate)
            {
                _builder.Append(chunk, 0, count);
                if (_builder.Length > _cap)
                    _builder.Remove(0, _builder.Length - _cap); // keep the tail
            }
        }
        public override string ToString()
        {
            lock (_gate) return _builder.ToString();
        }
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : throw new ArgumentException($"{name} must be a string");

    private static int GetInt(JsonElement root, string name, int fallback, int min, int max)
    {
        if (!root.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int result) ||
            result < min || result > max)
            throw new ArgumentException($"{name} must be an integer from {min} to {max}");
        return result;
    }

    private static bool GetBool(JsonElement root, string name, bool fallback)
    {
        if (!root.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean();
        throw new ArgumentException($"{name} must be a boolean");
    }
}
