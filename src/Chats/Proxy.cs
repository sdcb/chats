using System.Buffers;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Chats;

static class Proxy
{
    public static async Task Forward(HttpContext ctx, Identity caller, string path, HttpClient client)
    {
        string endpoint = ctx.Request.Path.Value![3..].TrimEnd('/').ToLowerInvariant();
        string protocol = endpoint switch { "/chat/completions" => "chat", "/responses" => "responses", "/responses/compact" => "compact", _ => "messages" };
        var meter = new Meter { Request = Guid.NewGuid().ToString("N"), Protocol = endpoint == "/messages/count_tokens" ? "count" : protocol };
        ctx.Response.Headers["X-Request-Id"] = meter.Request;
        using var buffer = await ReadBody(ctx);
        using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
        var root = doc.RootElement;
        string name = Turn.Model(root);
        meter.Stream = root.TryGetProperty("stream", out var flag) && flag.ValueKind == JsonValueKind.True;
        ctx.Items["turn"] = true;
        await using var turn = new Turn(caller, name, meter);
        var routes = turn.Routes(Capabilities.Required(meter.Protocol, root));
        if (routes.Length == 0) { await WebError.Send(ctx, turn.Status == 503 ? 503 : 404, "No enabled route for this model and protocol."); return; }
        var watch = turn.Watch;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            for (int i = 0; i < Math.Min(4, routes.Length); i++)
            {
                var route = routes[i];
                if (!await turn.Begin(route, timeout.Token))
                {
                    if (turn.Status == 429) ctx.Response.Headers.RetryAfter = "1";
                    await WebError.Send(ctx, turn.Status, turn.Status switch { 429 => "Rate or concurrency limit reached.", 402 => "Insufficient available balance.", _ => "Route unavailable." });
                    return;
                }
                bool retry = route.Retry && i + 1 < Math.Min(4, routes.Length) && !root.TryGetProperty("previous_response_id", out _);
                using var request = Prepare(ctx, route, protocol, endpoint, buffer, root);
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                var ct = idle.Token;
                HttpResponseMessage response;
                try
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(route.Timeout));
                    var start=Stopwatch.GetTimestamp();
                    response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    Perf.Mark("upstreamHeaders",start);
                }
                catch (HttpRequestException ex) when (retry && ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                    && ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused or System.Net.Sockets.SocketError.HostNotFound })
                {
                    turn.Attempt(502, true);
                    continue;
                }
                using (response)
                {
                    int status = (int)response.StatusCode;
                    bool again = retry && status is 429 or 503;
                    turn.Attempt(status, again);
                    if (again) continue;
                    await Relay(ctx, response, route, watch, meter, idle);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException)
        {
            meter.Uncertain = ex is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } &&
                ex.InnerException is not System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused };
            int status = turn.Status = ctx.RequestAborted.IsCancellationRequested ? 499 : ex is OperationCanceledException ? 504 : 502;
            if (ctx.Response.HasStarted || status == 499) ctx.Abort();
            else await WebError.Send(ctx, status, status == 504 ? "Upstream timed out." : "Upstream unavailable.");
        }
    }

    internal static int BodyLimit = 64 * 1024 * 1024;
    static async Task<MemoryStream> ReadBody(HttpContext ctx)
    {
        await using Stream? decoder = ctx.Request.Headers.ContentEncoding.ToString().Trim().ToLowerInvariant() switch
        {
            "" or "identity" => null,
            "gzip" => new System.IO.Compression.GZipStream(ctx.Request.Body, System.IO.Compression.CompressionMode.Decompress, true),
            "zstd" => new ZstdSharp.DecompressionStream(ctx.Request.Body, leaveOpen: true),
            _ => throw new BadHttpRequestException("Unsupported encoding.", 415)
        };
        var result = new MemoryStream();
        byte[] block = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int n;
            while ((n = await (decoder ?? ctx.Request.Body).ReadAsync(block, ctx.RequestAborted)) > 0)
            {
                if (result.Length + n > BodyLimit) throw new BadHttpRequestException("Payload exceeds limit.", 413);
                result.Write(block, 0, n);
            }
            return result;
        }
        catch (Exception ex) when (ex is InvalidDataException or ZstdSharp.ZstdException)
        { throw new BadHttpRequestException("Malformed compressed body.", 400); }
        finally { ArrayPool<byte>.Shared.Return(block, true); }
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
        foreach (string key in new[] { "anthropic-beta", "openai-beta", "accept", "x-client-request-id", "x-stainless-lang", "x-stainless-package-version", "x-codex-turn-metadata", "session_id", "conversation_id" })
            if (ctx.Request.Headers.TryGetValue(key, out var value)) request.Headers.TryAddWithoutValidation(key, value.ToArray());

        if (root.GetProperty("model").GetString() == route.Upstream)
            request.Content = new ByteArrayContent(original.GetBuffer(), 0, (int)original.Length);
        else
        {
            request.Content = new ByteArrayContent(Turn.Rewrite(root, route.Upstream));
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
        foreach (string header in new[] { "openai-processing-ms", "openai-version", "x-ratelimit-remaining-requests", "x-ratelimit-remaining-tokens", "x-codex-turn-state" })
            if (response.Headers.TryGetValues(header, out var values)) ctx.Response.Headers[header] = values.ToArray();
        if (response.Headers.TryGetValues("x-request-id", out var ids)) ctx.Response.Headers["x-upstream-request-id"] = ids.First();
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
                observer.Append(bytes.AsSpan(0, n));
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

    public void Observe(ReadOnlyMemory<byte> data)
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
                if (!streaming || type is "response.completed" or "response.done" or "response.failed" or "response.incomplete" or "response.cancelled" or "message_delta" || meter.Protocol == "chat")
                    meter.FinalUsage = true;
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
