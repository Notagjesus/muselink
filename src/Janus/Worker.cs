using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Janus;

// Local-worker plugin slot (0.4.1): Daedalus can ask a small model running
// in Ollama on Sean's own PC to do bounded grunt work (drafts, summaries,
// code checks) at zero token cost. Optional module with its own grant;
// the doorway stays lean. MuseLink proxies to a fixed loopback address only —
// the caller never supplies a URL — and only allowlisted models that fit
// an 8 GB-class GPU may run, so a too-big model cannot spill to CPU and
// crawl. Audit records model and character counts only, never bodies.
internal sealed class OllamaWorker
{
    public const int MaxPromptChars = 32768;
    public const int MaxSystemChars = 8192;
    public const int MaxResponseBytes = 1024 * 1024;
    public const int DefaultMaxTokens = 2048;
    public const int MaxMaxTokens = 8192;
    private static readonly TimeSpan GenerateTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TagsTimeout = TimeSpan.FromSeconds(5);

    // Models verified to fit Sean's RTX 2060 Super (8 GB) fully on GPU.
    // qwen2.5-coder:14b (9 GB) is deliberately excluded: it spills to CPU.
    public static readonly string[] AllowedModels =
    {
        "qwen2.5-coder:3b",
        "qwen2.5-coder:7b",
        "qwen3:8b",
        "qwen3.5:4b",
        "llama3:latest"
    };

    // Fixed loopback endpoint. No caller-supplied host, ever.
    private const string BaseUrl = "http://127.0.0.1:11434";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    // One generation at a time; the GPU serializes anyway. Extra callers
    // queue inside their own timeout instead of piling onto the card.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _cancelGate = new();
    private CancellationTokenSource _inFlight;

    // Stop all now / kill switch / token rotation cancel in-flight work,
    // exactly like jobs.
    public void CancelAll(string reason)
    {
        lock (_cancelGate)
        {
            try { _inFlight?.Cancel(); } catch { }
        }
        AuditLog.Write($"WORKER cancelled reason={reason}");
    }

    public static bool IsAllowedModel(string model) =>
        AllowedModels.Contains(model, StringComparer.Ordinal);

    public async Task<object> ModelsAsync()
    {
        var installed = new HashSet<string>(StringComparer.Ordinal);
        bool reachable = false;
        try
        {
            using var cts = new CancellationTokenSource(TagsTimeout);
            using var response = await Http.GetAsync(BaseUrl + "/api/tags", cts.Token);
            if (response.IsSuccessStatusCode)
            {
                reachable = true;
                string json = await ReadCappedAsync(response, cts.Token);
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.TryGetProperty("models", out var models) &&
                    models.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in models.EnumerateArray())
                    {
                        if (entry.TryGetProperty("name", out var name) &&
                            name.ValueKind == JsonValueKind.String)
                            installed.Add(name.GetString());
                    }
                }
            }
        }
        catch
        {
            reachable = false;
        }

        return new
        {
            ok = true,
            reachable,
            models = AllowedModels.Select(model => new
            {
                model,
                installed = installed.Contains(model)
            }).ToArray()
        };
    }

    // Throws ArgumentException for caller errors (400), InvalidOperation-
    // Exception when Ollama is unreachable or misbehaves (502 at the route).
    public async Task<object> GenerateAsync(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name is not ("model" or "prompt" or "system" or "maxTokens"))
                throw new ArgumentException($"unknown field: {property.Name}");
        }

        string model = RequiredWorkerString(root, "model", 128);
        if (!IsAllowedModel(model))
            throw new ArgumentException(
                $"model '{model}' is not allowlisted; allowed: {string.Join(", ", AllowedModels)}");
        string prompt = RequiredWorkerString(root, "prompt", MaxPromptChars);
        if (prompt.Length == 0)
            throw new ArgumentException("prompt must not be empty");
        string system = null;
        if (root.TryGetProperty("system", out var systemElement))
        {
            if (systemElement.ValueKind != JsonValueKind.String)
                throw new ArgumentException("system must be a string");
            system = systemElement.GetString();
            if (system != null && system.Length > MaxSystemChars)
                throw new ArgumentException("system is too long");
        }
        int maxTokens = DefaultMaxTokens;
        if (root.TryGetProperty("maxTokens", out var maxTokensElement))
        {
            if (maxTokensElement.ValueKind != JsonValueKind.Number ||
                !maxTokensElement.TryGetInt32(out maxTokens) ||
                maxTokens < 1 || maxTokens > MaxMaxTokens)
                throw new ArgumentException($"maxTokens must be an integer from 1 to {MaxMaxTokens}");
        }

        using var cts = new CancellationTokenSource(GenerateTimeout);
        lock (_cancelGate) _inFlight = cts;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _gate.WaitAsync(cts.Token);
            try
            {
                var payload = new Dictionary<string, object>
                {
                    ["model"] = model,
                    ["prompt"] = prompt,
                    ["stream"] = false,
                    ["options"] = new Dictionary<string, object>
                    {
                        ["num_predict"] = maxTokens
                    }
                };
                if (!string.IsNullOrEmpty(system))
                    payload["system"] = system;

                using var content = new StringContent(
                    JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var response = await Http.PostAsync(
                    BaseUrl + "/api/generate", content, cts.Token);
                string json = await ReadCappedAsync(response, cts.Token);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(
                        $"Ollama returned {(int)response.StatusCode} for model {model}");

                using var document = JsonDocument.Parse(json);
                var result = document.RootElement;
                string text = result.TryGetProperty("response", out var textElement) &&
                              textElement.ValueKind == JsonValueKind.String
                    ? textElement.GetString() ?? ""
                    : "";
                long evalCount = OptionalLong(result, "eval_count");
                long evalDurationNs = OptionalLong(result, "eval_duration");
                long totalDurationNs = OptionalLong(result, "total_duration");
                double tokensPerSecond = evalCount > 0 && evalDurationNs > 0
                    ? evalCount / (evalDurationNs / 1_000_000_000.0)
                    : 0;

                AuditLog.Write(
                    $"WORKER model={model} promptChars={prompt.Length} " +
                    $"responseChars={text.Length} evalTokens={evalCount} ms={stopwatch.ElapsedMilliseconds}");
                return new
                {
                    ok = true,
                    model,
                    response = text,
                    evalCount,
                    evalDurationNs,
                    totalDurationNs,
                    tokensPerSecond = Math.Round(tokensPerSecond, 1)
                };
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            AuditLog.Write(
                $"WORKER model={model} promptChars={prompt.Length} cancelled ms={stopwatch.ElapsedMilliseconds}");
            throw new InvalidOperationException(
                "worker request cancelled or timed out (5 minute cap, or grants were stopped)");
        }
        catch (HttpRequestException)
        {
            AuditLog.Write(
                $"WORKER model={model} promptChars={prompt.Length} unreachable ms={stopwatch.ElapsedMilliseconds}");
            throw new InvalidOperationException(
                "Ollama is not reachable on 127.0.0.1:11434; start Ollama on the PC and retry");
        }
        finally
        {
            lock (_cancelGate)
            {
                if (ReferenceEquals(_inFlight, cts)) _inFlight = null;
            }
        }
    }

    private static async Task<string> ReadCappedAsync(
        HttpResponseMessage response, CancellationToken token)
    {
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, token)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new InvalidOperationException("Ollama response exceeded the 1 MB cap");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string RequiredWorkerString(JsonElement root, string name, int maxLength)
    {
        if (!root.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"{name} must be a string");
        string result = value.GetString() ?? "";
        if (result.Length > maxLength)
            throw new ArgumentException($"{name} is too long (cap {maxLength} chars)");
        return result;
    }

    private static long OptionalLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long result)
            ? result
            : 0;
}
