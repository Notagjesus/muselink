using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// MuseLink Relay (optional): the meeting point so MuseLink needs no
// inbound ports. MuseLink dials out over a TLS WebSocket; your Muse calls
// HTTPS /d/{deviceId}/... and the relay forwards through that socket.
// The relay is a dumb pipe: it stores only SHA-256 token hashes, never
// logs bodies or tokens, and cannot grant access — MuseLink on the PC
// validates the token and enforces grants/trusted mode/kill switch.
// Created by Ivan Shaw with Deadalus (Muse), a team effort, 2026-12-14.

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.UseWebSockets();

const int MaxMessageBytes = 64 * 1024 * 1024;

// MUSELINK_RELAY_DEVICES= (legacy JANUS_RELAY_DEVICES also accepted)"deviceId:sha256hex,deviceId2:sha256hex"
var deviceHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var pair in (Environment.GetEnvironmentVariable("MUSELINK_RELAY_DEVICES") ?? Environment.GetEnvironmentVariable("JANUS_RELAY_DEVICES") ?? "")
             .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
{
    var parts = pair.Split(':', 2);
    if (parts.Length == 2) deviceHashes[parts[0]] = parts[1].ToLowerInvariant();
}

var tunnels = new ConcurrentDictionary<string, Tunnel>(StringComparer.OrdinalIgnoreCase);

static string HashToken(string token) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

static string Bearer(HttpRequest request)
{
    string header = request.Headers.Authorization.ToString();
    return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? header[7..].Trim() : "";
}

app.MapGet("/health", () => Results.Json(new
{
    ok = true,
    service = "MuseLinkRelay",
    version = "0.7.0",
    devicesOnline = tunnels.Count
}));

// MuseLink dial-out endpoint.
app.Map("/tunnel", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }
    string deviceId = context.Request.Headers["X-MuseLink-Device"].ToString();
    if (string.IsNullOrEmpty(deviceId))
        deviceId = context.Request.Headers["X-Janus-Device"].ToString(); // legacy client compat
    string token = Bearer(context.Request);
    if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token) ||
        !deviceHashes.TryGetValue(deviceId, out var expected) ||
        !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(HashToken(token)), Encoding.UTF8.GetBytes(expected)))
    {
        context.Response.StatusCode = 401;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var tunnel = new Tunnel(socket);
    tunnels[deviceId] = tunnel;
    Console.WriteLine($"tunnel connected device={deviceId}");
    try { await tunnel.PumpAsync(context.RequestAborted); }
    catch { /* disconnects are normal */ }
    finally
    {
        tunnels.TryRemove(new KeyValuePair<string, Tunnel>(deviceId, tunnel));
        Console.WriteLine($"tunnel disconnected device={deviceId}");
    }
});

// Muse-facing API: forward everything under /d/{deviceId}/ to MuseLink.
app.Map("/d/{deviceId}/{**path}", async (string deviceId, string path, HttpContext context) =>
{
    if (!tunnels.TryGetValue(deviceId, out var tunnel))
    {
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new { ok = false, error = "MuseLink is not connected to the relay" });
        return;
    }

    using var bodyStream = new MemoryStream();
    await context.Request.Body.CopyToAsync(bodyStream);
    if (bodyStream.Length > MaxMessageBytes)
    {
        context.Response.StatusCode = 413;
        return;
    }

    var headers = new Dictionary<string, string>();
    foreach (var header in context.Request.Headers)
    {
        if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
        headers[header.Key] = header.Value.ToString();
    }

    string id = Guid.NewGuid().ToString("N");
    string envelope = JsonSerializer.Serialize(new
    {
        id,
        method = context.Request.Method,
        path = "/" + (path ?? "") + context.Request.QueryString,
        headers,
        bodyBase64 = Convert.ToBase64String(bodyStream.ToArray())
    });

    string replyJson;
    try
    {
        replyJson = await tunnel.RequestAsync(id, envelope, context.RequestAborted);
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 502;
        await context.Response.WriteAsJsonAsync(new { ok = false, error = $"relay forward failed: {ex.GetType().Name}" });
        return;
    }

    using var doc = JsonDocument.Parse(replyJson);
    var root = doc.RootElement;
    context.Response.StatusCode = root.GetProperty("status").GetInt32();
    if (root.TryGetProperty("headers", out var responseHeaders))
        foreach (var header in responseHeaders.EnumerateObject())
        {
            if (header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                header.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;
            context.Response.Headers[header.Name] = header.Value.GetString();
        }
    byte[] responseBody = Convert.FromBase64String(
        root.TryGetProperty("bodyBase64", out var b) ? b.GetString() ?? "" : "");
    await context.Response.Body.WriteAsync(responseBody);
});

app.Run();

sealed class Tunnel
{
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();

    public Tunnel(WebSocket socket) => _socket = socket;

    public async Task<string> RequestAsync(string id, string envelope, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await _sendGate.WaitAsync(ct);
            try
            {
                await _socket.SendAsync(Encoding.UTF8.GetBytes(envelope),
                    WebSocketMessageType.Text, true, ct);
            }
            finally { _sendGate.Release(); }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            return await completion.Task.WaitAsync(timeout.Token);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async Task PumpAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (_socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, result.Count);
                if (message.Length > 64 * 1024 * 1024) return;
            } while (!result.EndOfMessage);

            string json = Encoding.UTF8.GetString(message.ToArray());
            try
            {
                using var doc = JsonDocument.Parse(json);
                string id = doc.RootElement.GetProperty("id").GetString() ?? "";
                if (_pending.TryRemove(id, out var completion))
                    completion.TrySetResult(json);
            }
            catch { /* malformed replies are dropped */ }
        }
    }
}
