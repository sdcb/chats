using System.Buffers;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Chats;

static class Proxy
{
    public static async Task Forward(HttpContext ctx, Identity caller, string path, HttpClient client)
    {
        var watch = Stopwatch.StartNew();
        string endpoint = ctx.Request.Path.Value![3..].TrimEnd('/').ToLowerInvariant();
        string protocol = endpoint switch { "/chat/completions" => "chat", "/responses" => "responses", _ => "messages" };
        bool count = endpoint == "/messages/count_tokens";
        string id = Guid.NewGuid().ToString("N");
        ctx.Response.Headers["X-Request-Id"] = id;
        using var buffer = new MemoryStream();
        await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted);
        using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("model", out var model)
            || model.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(model.GetString())
            || root.EnumerateObject().Count(p => p.NameEquals("model")) != 1)
        {
            await WebError.Send(ctx, 400, "Expected one model name.");
            return;
        }
        string name = model.GetString()!;
        Destination[] routes;
        using (var db = new Store(path)) routes = db.Resolve(name, caller.UserId, protocol);
        if (routes.Length == 0) { await WebError.Send(ctx, 404, "No enabled route for this model and protocol."); return; }
        routes = Admission.PreferHealthy(routes);
        var meter = new Meter { Request = id, Protocol = count ? "count" : protocol, Stream = root.TryGetProperty("stream", out var flag) && flag.ValueKind == JsonValueKind.True };
        var route = routes[0];
        bool reserved = false, dispatched = false;
        int status = 502;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            for (int i = 0; i < Math.Min(2, routes.Length); i++)
            {
                dispatched = false;
                using (var db = new Store(path))
                {
                    if (!Admission.Enter(db, caller, routes[i], meter))
                    {
                        status = 429;
                        ctx.Response.Headers.RetryAfter = "1";
                        await WebError.Send(ctx, 429, "Concurrency limit reached.");
                        return;
                    }
                    if (!db.Reserve(caller, name, routes[i], meter))
                    {
                        status = 402;
                        await WebError.Send(ctx, 402, "Insufficient available balance.");
                        return;
                    }
                }
                reserved = true;
                route = routes[i];
                dispatched = true;
                bool retry = i == 0 && route.Retry && routes.Length > 1;
                using var request = Prepare(ctx, route, protocol, endpoint, buffer, root);
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                var ct = idle.Token;
                HttpResponseMessage response;
                try
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(route.Timeout));
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                }
                catch (HttpRequestException ex) when (retry && ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                    && ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused or System.Net.Sockets.SocketError.HostNotFound })
                {
                    using var db = new Store(path);
                    db.Attempt(meter, route, 502, watch.ElapsedMilliseconds);
                    Admission.Observe(route.ChannelId, 502);
                    meter.Retries++;
                    continue;
                }
                using (response)
                {
                    status = (int)response.StatusCode;
                    using (var db = new Store(path)) db.Attempt(meter, route, status, watch.ElapsedMilliseconds);
                    if (retry && status is 429 or 503) { Admission.Observe(route.ChannelId, status); meter.Retries++; continue; }
                    await Relay(ctx, response, route, watch, meter, idle);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException)
        {
            meter.Uncertain = ex is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } &&
                ex.InnerException is not System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused };
            status = ctx.RequestAborted.IsCancellationRequested ? 499 : ex is OperationCanceledException ? 504 : 502;
            if (ctx.Response.HasStarted || status == 499) ctx.Abort();
            else await WebError.Send(ctx, status, status == 504 ? "Upstream timed out." : "Upstream unavailable.");
        }
        finally
        {
            Admission.Exit(id);
            if (reserved)
            {
                if (dispatched) Admission.Observe(route.ChannelId, status);
                using var db = new Store(path);
                db.Record(caller, name, route, status, watch.ElapsedMilliseconds, meter);
            }
        }
    }

    static HttpRequestMessage Prepare(HttpContext ctx, Destination route, string protocol, string endpoint, MemoryStream original, JsonElement root)
    {
        string suffix = ctx.Request.Query.ContainsKey("beta") ? "?beta=" + Uri.EscapeDataString(ctx.Request.Query["beta"].ToString()) : "";
        var request = new HttpRequestMessage(HttpMethod.Post, route.BaseUrl + endpoint + suffix);
        if (protocol == "messages")
        {
            if (route.Secret != "") request.Headers.Add("x-api-key", route.Secret);
            request.Headers.TryAddWithoutValidation("anthropic-version", ctx.Request.Headers["anthropic-version"].FirstOrDefault() ?? "2023-06-01");
        }
        else if (route.Secret != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", route.Secret);
        foreach (string key in new[] { "anthropic-beta", "openai-beta", "accept" })
            if (ctx.Request.Headers.TryGetValue(key, out var value)) request.Headers.TryAddWithoutValidation(key, value.ToArray());

        if (root.GetProperty("model").GetString() == route.Upstream)
            request.Content = new ByteArrayContent(original.GetBuffer(), 0, (int)original.Length);
        else
        {
            using var payload = new MemoryStream();
            using (var json = new Utf8JsonWriter(payload))
            {
                json.WriteStartObject();
                foreach (var prop in root.EnumerateObject())
                    if (prop.NameEquals("model")) json.WriteString("model", route.Upstream);
                    else prop.WriteTo(json);
                json.WriteEndObject();
            }
            request.Content = new ByteArrayContent(payload.GetBuffer(), 0, (int)payload.Length);
        }
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    static async Task Relay(HttpContext ctx, HttpResponseMessage response, Destination route, Stopwatch watch, Meter meter, CancellationTokenSource idle)
    {
        var ct = idle.Token;
        ctx.Response.StatusCode = (int)response.StatusCode;
        ctx.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        if (response.Headers.RetryAfter != null) ctx.Response.Headers.RetryAfter = response.Headers.RetryAfter.ToString();
        if (response.Content.Headers.ContentEncoding.Count > 0) ctx.Response.Headers.ContentEncoding = string.Join(", ", response.Content.Headers.ContentEncoding);
        meter.Stream = response.Content.Headers.ContentType?.MediaType == "text/event-stream";
        if (meter.Stream) ctx.Response.Headers["X-Accel-Buffering"] = "no";
        using var source = await response.Content.ReadAsStreamAsync(ct);
        using var observer = new UsageObserver(meter.Stream, watch, meter);
        byte[] bytes = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            int n;
            while ((n = await source.ReadAsync(bytes, ct)) > 0)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(route.Timeout));
                if (response.IsSuccessStatusCode) observer.Append(bytes.AsSpan(0, n));
                await ctx.Response.Body.WriteAsync(bytes.AsMemory(0, n), ct);
                if (meter.Stream) await ctx.Response.Body.FlushAsync(ct);
            }
            observer.Finish();
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, true); }
    }
}

// Observe a bounded copy without reserializing or delaying upstream bytes.
sealed class UsageObserver(bool streaming, Stopwatch clock, Meter meter) : IDisposable
{
    readonly MemoryStream buffer = new();
    bool overflow;
    readonly MemoryStream payload = new();
    bool truncated;
    public void Dispose() { buffer.Dispose(); payload.Dispose(); }
    public void Append(ReadOnlySpan<byte> data)
    {
        if (!streaming) meter.Ttft ??= clock.ElapsedMilliseconds;
        while (!data.IsEmpty)
        {
            int end = streaming ? data.IndexOf((byte)'\n') : -1;
            var part = end < 0 ? data : data[..end];
            if (buffer.Length + part.Length > 1024 * 1024) overflow = true;
            if (!overflow) buffer.Write(part);
            if (end < 0) break;
            Line();
            data = data[(end + 1)..];
        }
    }

    void Line()
    {
        var line = buffer.GetBuffer().AsSpan(0, (int)buffer.Length).TrimEnd((byte)'\r');
        if (overflow) truncated = true;
        else if (line.IsEmpty) Dispatch();
        else if (line.StartsWith("data:"u8))
        {
            var value = line[5..].TrimStart((byte)' ');
            if (payload.Length + value.Length + 1 > 1024 * 1024) truncated = true;
            if (!truncated) { payload.Write(value); payload.WriteByte((byte)'\n'); }
        }
        buffer.SetLength(0);
        overflow = false;
    }

    void Dispatch()
    {
        if (!truncated && payload.Length > 0)
        {
            var bytes = payload.GetBuffer().AsMemory(0, (int)payload.Length);
            if (!bytes.Span.StartsWith("[DONE]"u8)) Observe(bytes);
        }
        payload.SetLength(0);
        truncated = false;
    }

    public void Finish()
    {
        if (streaming) { Line(); Dispatch(); }
        else if (!overflow && buffer.Length > 0) Observe(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
    }

    static long? Tokens(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int v) && v >= 0 ? v : null;

    void Observe(ReadOnlyMemory<byte> data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object) return;
            string? type = obj.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() : null;
            if (type is "response.failed" or "error" || obj.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object) meter.Uncertain = true;
            if (type == "message_start") meter.Incomplete = true;
            if (type == "message_delta") meter.Incomplete = false;
            if (streaming && type is "response.output_text.delta" or "response.function_call_arguments.delta" or "response.reasoning_summary_text.delta" or "content_block_delta")
                meter.Ttft ??= clock.ElapsedMilliseconds;
            var body = obj;
            if (obj.TryGetProperty("response", out var resp) && resp.ValueKind == JsonValueKind.Object) body = resp;
            if (obj.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object) body = msg;
            if (meter.Protocol == "count") { meter.Input = Tokens(body, "input_tokens"); meter.Output = 0; }
            if (body.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                meter.Input = Tokens(usage, "prompt_tokens") ?? Tokens(usage, "input_tokens") ?? meter.Input;
                meter.Output = Tokens(usage, "completion_tokens") ?? Tokens(usage, "output_tokens") ?? meter.Output;
                meter.Cached = Tokens(usage, "cache_read_input_tokens") ?? Tokens(usage, "prompt_cache_hit_tokens") ?? meter.Cached;
                meter.Written = Tokens(usage, "cache_creation_input_tokens") ?? meter.Written;
                if ((usage.TryGetProperty("prompt_tokens_details", out var details) || usage.TryGetProperty("input_tokens_details", out details)) && details.ValueKind == JsonValueKind.Object)
                    meter.Cached = Tokens(details, "cached_tokens") ?? meter.Cached;
            }
            if (streaming && meter.Ttft == null && obj.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array)
                foreach (var choice in choices.EnumerateArray())
                    if (choice.ValueKind == JsonValueKind.Object && choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object
                        && delta.EnumerateObject().Any(p => p.Name is "content" or "reasoning_content" or "tool_calls"
                            && p.Value.ValueKind is not JsonValueKind.Null && p.Value.ToString().Length > 0))
                        meter.Ttft ??= clock.ElapsedMilliseconds;
        }
        catch (JsonException) { /* Opaque upstream data must still pass through. */ }
    }
}
