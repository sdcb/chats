using System.Net.WebSockets;
using System.Text.Json;

namespace Chats;

static class ResponsesSocket
{
    internal static async Task<byte[]> Receive(WebSocket socket, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var bytes = new byte[16384];
        while (true)
        {
            var part = await socket.ReceiveAsync(bytes.AsMemory(), ct);
            if (part.MessageType == WebSocketMessageType.Close) return [];
            if (part.MessageType != WebSocketMessageType.Text || buffer.Length + part.Count > Proxy.BodyLimit)
                throw new InvalidDataException("Invalid WebSocket frame.");
            buffer.Write(bytes, 0, part.Count);
            if (part.EndOfMessage) return buffer.ToArray();
        }
    }

    internal static ClientWebSocket Client(Destination route, string? beta)
    {
        var client = new ClientWebSocket();
        client.Options.Proxy = null;
        if (route.Secret != "") client.Options.SetRequestHeader("Authorization", "Bearer " + route.Secret);
        client.Options.SetRequestHeader("OpenAI-Beta", beta ?? "responses_websockets=2026-02-06");
        return client;
    }

    internal static Uri Endpoint(Destination route)
    {
        var uri = new Uri(route.BaseUrl + "/responses");
        return new UriBuilder(uri) { Scheme = uri.Scheme == "https" ? "wss" : "ws", Port = uri.Port }.Uri;
    }

    public static async Task Run(HttpContext ctx, string path)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { await WebError.Send(ctx, 426, "WebSocket upgrade required."); return; }
        string key = Access.Key(ctx);
        if (key == "") { await WebError.Send(ctx, 403, "API key required."); return; }
        using var downstream = await ctx.WebSockets.AcceptWebSocketAsync();
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        ClientWebSocket? upstream = null;
        Destination? pinned = null;
        string? model = null;
        using var idle = new CancellationTokenSource();
        async Task Error(int status)
        {
            if (downstream.State != WebSocketState.Open) return;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new SocketError("error", status,
                new Problem(status switch { 429 => "Capacity exceeded. Retry after 1 second.", 402 => "Insufficient balance.", 401 => "Authentication required.", _ => "Unable to continue. Reconnect or use HTTP." },
                status == 429 ? "rate_limit_error" : "invalid_request_error"), status == 429 ? 1 : null), Wire.Default.SocketError);
            idle.CancelAfter(2000);
            await downstream.SendAsync(bytes, WebSocketMessageType.Text, true, idle.Token);
        }
        Task<byte[]> incoming = Receive(downstream, life.Token);
        try
        {
            while (!life.IsCancellationRequested)
            {
                if (await Task.WhenAny(incoming, Engine.Live.DrainSignal.Task).WaitAsync(TimeSpan.FromMinutes(15), life.Token) != incoming || Engine.Live.Draining) break;
                byte[] data = await incoming.WaitAsync(TimeSpan.FromMinutes(15), life.Token);
                if (data.Length == 0) break;
                using var doc = JsonDocument.Parse(data);
                var obj = doc.RootElement;
                if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("type", out var type) || type.GetString() != "response.create")
                { await Error(400); break; }
                bool nested = obj.TryGetProperty("response", out var response);
                if (nested && (obj.TryGetProperty("model", out _) || obj.EnumerateObject().Count(p => p.NameEquals("response")) != 1))
                { await Error(400); break; }
                string name = Turn.Model(nested ? response : obj);
                Identity? who;
                who = Engine.Live.Data.Authenticate(key);
                if (who == null) { await Error(401); break; }
                var meter = new Meter { Protocol = "ws", Request = Guid.NewGuid().ToString("N"), Stream = true };
                ctx.Items["turn"] = true;
                await using var turn = new Turn(who, name, meter);
                var routes = Capabilities.NeedsCompaction(nested ? response : obj) ? turn.Routes("ws", "compact-v2") : turn.Routes("ws");
                var route = routes.FirstOrDefault(r => pinned == null || (name == model && pinned.ChannelId == r.ChannelId &&
                    pinned.BaseUrl == r.BaseUrl && pinned.Upstream == r.Upstream && pinned.Secret == r.Secret));
                if (route == null) { turn.Status = turn.Status == 503 ? 503 : 404; await Error(turn.Status); break; }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(30));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                var ct = timeout.Token;
                incoming = Receive(downstream, life.Token);
                var admission = turn.Begin(route, ct);
                if (await Task.WhenAny(admission, incoming) == incoming)
                {
                    timeout.Cancel();
                    try { await admission; } catch (OperationCanceledException) { }
                    turn.Status = 499;
                    break;
                }
                if (!await admission) { await Error(turn.Status); break; }
                bool dispatched = false;
                try
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(route.Timeout));
                    if (upstream == null)
                    {
                        upstream = Client(route, ctx.Request.Headers["OpenAI-Beta"].FirstOrDefault());
                        foreach (string header in new[] { "session_id", "conversation_id", "x-codex-turn-state", "x-codex-turn-metadata" })
                            if (ctx.Request.Headers.TryGetValue(header, out var value)) upstream.Options.SetRequestHeader(header, value.ToString());
                        await upstream.ConnectAsync(Endpoint(route), ct);
                        pinned = route; model = name;
                    }
                    dispatched = true;
                    await upstream.SendAsync(route.Upstream == name ? data : Turn.Rewrite(obj, route.Upstream, nested), WebSocketMessageType.Text, true, ct);
                    using var observer = new UsageObserver(true, turn.Watch, meter);
                    while (true)
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(route.Timeout));
                        var read = Receive(upstream, ct);
                        while (await Task.WhenAny(read, incoming) == incoming)
                        {
                            var control = await incoming;
                            if (control.Length == 0) { turn.Status = 499; meter.Uncertain = true; return; }
                            using var cmd = JsonDocument.Parse(control);
                            if (!cmd.RootElement.TryGetProperty("type", out var op) || op.GetString() is not ("response.cancel" or "response.processed"))
                            { meter.Uncertain = true; await Error(409); return; }
                            await upstream.SendAsync(control, WebSocketMessageType.Text, true, ct);
                            incoming = Receive(downstream, life.Token);
                        }
                        byte[] frame = await read;
                        if (frame.Length == 0) throw new WebSocketException();
                        using var parsed = JsonDocument.Parse(frame);
                        var kind = parsed.RootElement.TryGetProperty("type", out var k) ? k.GetString() : null;
                        observer.Observe(frame);
                        bool done = kind is "response.completed" or "response.done" or "response.failed" or "response.incomplete" or "response.cancelled" or "response.canceled" or "error";
                        if (done)
                        {
                            turn.Attempt(kind switch { "response.failed" or "error" => 502, "response.cancelled" or "response.canceled" => 499, _ => 200 });
                            if (turn.Status == 499) meter.Uncertain = true;
                            await turn.DisposeAsync();
                        }
                        await downstream.SendAsync(frame, WebSocketMessageType.Text, true, ct);
                        if (done) break;
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or JsonException)
                {
                    meter.Uncertain = dispatched;
                    turn.Status = ctx.RequestAborted.IsCancellationRequested ? 499 : e is OperationCanceledException ? 504 : 502;
                    if (turn.Status != 499) await Error(turn.Status);
                    break;
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or TimeoutException or OperationCanceledException or JsonException or InvalidOperationException or ArgumentException or IOException)
        {
            if (e is JsonException or ArgumentException or InvalidDataException)
                try { await Error(400); } catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }
        finally
        {

            if (upstream?.State == WebSocketState.Open)
            {
                using var finish = new CancellationTokenSource(1000);
                try { await upstream.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", finish.Token); }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            }
            upstream?.Dispose();
            using var close = new CancellationTokenSource(1500);
            if (downstream.State is WebSocketState.Open or WebSocketState.CloseReceived)
                try
                {
                    await downstream.CloseOutputAsync(Engine.Live.Draining ? (WebSocketCloseStatus)1012 : WebSocketCloseStatus.NormalClosure, "", close.Token);
                    // Cancelling an outstanding receive aborts the socket. Give the peer a
                    // chance to acknowledge the close frame before disposing the transport.
                    if (downstream.State == WebSocketState.CloseSent)
                    {
                        await incoming.WaitAsync(close.Token);
                        while (downstream.State == WebSocketState.CloseSent)
                            await Receive(downstream, close.Token);
                    }
                }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidDataException) { }
            life.Cancel();
        }
    }
}

record SocketError(string Type, int Status, Problem Error, int? RetryAfter);
