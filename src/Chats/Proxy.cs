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
        using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("model", out var model)
            || model.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(model.GetString())
            || root.EnumerateObject().Count(p => p.NameEquals("model")) != 1)
        {
            await WebError.Send(ctx, 400, "Expected one model name.");
            return;
        }
        string name = model.GetString()!;
        Destination? route;
        using (var db = new Store(path)) route = db.Resolve(name,caller.UserId,"chat").FirstOrDefault();
        if (route == null) { await WebError.Send(ctx, 404, "No enabled route for this model."); return; }

        var meter = new Meter { Stream = root.TryGetProperty("stream", out var flag) && flag.ValueKind == JsonValueKind.True };
        using var request = new HttpRequestMessage(HttpMethod.Post, route.BaseUrl + "/chat/completions");
        if (route.Secret.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", route.Secret);
        using var payload = new MemoryStream();
        using (var json = new Utf8JsonWriter(payload))
        {
            json.WriteStartObject();
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.NameEquals("model")) json.WriteString("model", route.Upstream);
                else prop.WriteTo(json);
            }
            json.WriteEndObject();
        }
        payload.Position = 0;
        request.Content = new StreamContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var ct = timeout.Token;
        int status = 502;
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            status = (int)response.StatusCode;
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
            // Never serve upstream HTML with dashboard privileges.
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
            if (response.Headers.RetryAfter != null) ctx.Response.Headers.RetryAfter = response.Headers.RetryAfter.ToString();
            bool sse = response.Content.Headers.ContentType?.MediaType == "text/event-stream";
            if (sse) ctx.Response.Headers["X-Accel-Buffering"] = "no";
            meter.Stream = sse;
            using var source = await response.Content.ReadAsStreamAsync(ct);
            using var observer = new UsageObserver(sse, watch, meter);
            byte[] bytes = ArrayPool<byte>.Shared.Rent(32768);
            try
            {
                int n;
                while ((n = await source.ReadAsync(bytes, ct)) > 0)
                {
                    if (response.IsSuccessStatusCode) observer.Append(bytes.AsSpan(0, n));
                    await ctx.Response.Body.WriteAsync(bytes.AsMemory(0, n), ct);
                }
                observer.Finish();
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, true); }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException)
        {
            status = ctx.RequestAborted.IsCancellationRequested ? 499 : ct.IsCancellationRequested ? 504 : 502;
            if (ctx.Response.HasStarted || status == 499) ctx.Abort();
            else await WebError.Send(ctx, status, status == 504 ? "Upstream timed out." : "Upstream unavailable.");
        }
        finally
        {
            using var db = new Store(path);
            db.Record(caller, name, route, status, watch.ElapsedMilliseconds, meter);
        }
    }
}

// Observe a bounded copy without reserializing or delaying upstream bytes.
sealed class UsageObserver(bool streaming, Stopwatch clock, Meter meter) : IDisposable
{
    readonly MemoryStream buffer = new();
    bool overflow;
    public void Dispose() => buffer.Dispose();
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
            Finish();
            data = data[(end + 1)..];
        }
    }

    public void Finish()
    {
        if (!overflow && buffer.Length > 0)
        {
            var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
            if (!streaming) Observe(bytes);
            else if (bytes.Span.StartsWith("data:"u8) && !bytes.Span[5..].TrimStart((byte)' ').StartsWith("[DONE]"u8))
                Observe(bytes[5..]);
        }
        buffer.SetLength(0);
        overflow = false;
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
            if (obj.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                meter.Input = Tokens(usage, "prompt_tokens");
                meter.Output = Tokens(usage, "completion_tokens");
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
