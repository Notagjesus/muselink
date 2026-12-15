using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Janus;

// MuseLink's own dial-out tunnel (optional). MuseLink opens a TLS WebSocket
// to a relay and serves forwarded HTTPS requests by calling its own
// loopback API, so grants/trusted mode/kill switch/audit are enforced
// exactly as for local calls. Default OFF until the user pairs.
internal sealed class TunnelClient : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024 * 1024;
    private readonly Func<AppConfig> _config;
    private readonly HttpClient _local = new() { Timeout = TimeSpan.FromMinutes(5) };
    private CancellationTokenSource _cts;
    private Task _loop;

    public bool Connected { get; private set; }
    public string LastError { get; private set; } = "";

    public TunnelClient(Func<AppConfig> config) => _config = config;

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        Connected = false;
    }

    public void Dispose() { Stop(); _local.Dispose(); }

    private async Task RunAsync(CancellationToken ct)
    {
        int backoffSeconds = 2;
        while (!ct.IsCancellationRequested)
        {
            var config = _config();
            if (!config.TunnelEnabled || string.IsNullOrWhiteSpace(config.RelayUrl))
            {
                await Task.Delay(2000, ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                await ConnectOnceAsync(config, ct).ConfigureAwait(false);
                backoffSeconds = 2;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name;
                AuditLog.Write($"TUNNEL disconnected error={ex.GetType().Name} detail={ex.Message}");
            }
            Connected = false;
            try { await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            backoffSeconds = Math.Min(backoffSeconds * 2, 60);
        }
    }

    private async Task ConnectOnceAsync(AppConfig config, CancellationToken ct)
    {
        string relay = config.RelayUrl.Trim().TrimEnd('/');
        bool localTest = relay.Contains("localhost") || relay.Contains("127.0.0.1");
        if (!relay.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) &&
            !(localTest && relay.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Relay address must start with wss://");

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + config.Token);
        socket.Options.SetRequestHeader("X-MuseLink-Device", config.DeviceId);
        socket.Options.SetRequestHeader("X-Janus-Device", config.DeviceId); // legacy relay compat
        await socket.ConnectAsync(new Uri(relay + "/tunnel"), ct).ConfigureAwait(false);
        Connected = true;
        LastError = "";
        AuditLog.Write("TUNNEL connected");

        var buffer = new byte[64 * 1024];
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxMessageBytes) return;
            } while (!result.EndOfMessage);

            string reply = await HandleAsync(config, Encoding.UTF8.GetString(message.ToArray()), ct)
                .ConfigureAwait(false);
            byte[] bytes = Encoding.UTF8.GetBytes(reply);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
    }

    // Forward one envelope to the loopback API and wrap the response.
    private async Task<string> HandleAsync(AppConfig config, string json, CancellationToken ct)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetString() ?? "";
            string method = root.GetProperty("method").GetString() ?? "GET";
            string path = root.GetProperty("path").GetString() ?? "/";
            if (!path.StartsWith("/")) path = "/" + path;

            using var request = new HttpRequestMessage(new HttpMethod(method),
                $"http://127.0.0.1:{config.Port}{path}");
            if (root.TryGetProperty("headers", out var headers))
                foreach (var header in headers.EnumerateObject())
                {
                    if (header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                        header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    request.Headers.TryAddWithoutValidation(header.Name, header.Value.GetString());
                }
            if (root.TryGetProperty("bodyBase64", out var bodyEl) &&
                bodyEl.GetString() is { Length: > 0 } body64)
            {
                byte[] body = Convert.FromBase64String(body64);
                request.Content = new ByteArrayContent(body);
                if (headers.ValueKind == JsonValueKind.Object &&
                    headers.TryGetProperty("Content-Type", out var contentType))
                    request.Content.Headers.ContentType =
                        MediaTypeHeaderValue.Parse(contentType.GetString());
            }

            using var response = await _local.SendAsync(request, ct).ConfigureAwait(false);
            byte[] responseBody = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var responseHeaders = new Dictionary<string, string>();
            foreach (var header in response.Headers)
                responseHeaders[header.Key] = string.Join(", ", header.Value);
            foreach (var header in response.Content.Headers)
                responseHeaders[header.Key] = string.Join(", ", header.Value);

            return JsonSerializer.Serialize(new
            {
                id,
                status = (int)response.StatusCode,
                headers = responseHeaders,
                bodyBase64 = Convert.ToBase64String(responseBody)
            });
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                id,
                status = 502,
                headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                bodyBase64 = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes($"{{\"ok\":false,\"error\":\"tunnel forward failed: {ex.GetType().Name}\"}}"))
            });
        }
    }
}
