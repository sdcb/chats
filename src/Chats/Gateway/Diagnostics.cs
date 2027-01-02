using System.Diagnostics;
using System.Net.WebSockets;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Chats;

record Probe(long Channel, string Protocol, long Created, int Status, long Latency, string Detail, ProbeDiagnostic? Diagnostic = null)
{
    public string Detected => Diagnostic?.Kind switch
    {
        "unsupported" or "incompatible" => "no",
        null when Status is >= 200 and < 300 => "yes",
        _ => "unknown"
    };
}
record ProbeInput(long Channel, string? Protocol, string? Suite);
record Target(long Id, string Name, string BaseUrl, string Secret, string Model, string Protocols, string? Health, long Revision);
record Circuit(long Channel, string Protocol, long RetryAt, bool Testing);

static class Circuits
{
    static readonly Lock Gate = new();
    static readonly Dictionary<(long, string), Circuit> Open = [];
    static readonly Dictionary<(long, string), int> Failures = [];
    public static Circuit[] Snapshot() { lock (Gate) return Open.Values.ToArray(); }
    public static bool CanTry(long channel, string protocol, bool acquire = false)
    {
        lock (Gate)
        {
            foreach (var p in new[] { "health", protocol })
                if (Open.TryGetValue((channel, p), out var item) && item.RetryAt > Store.Now) return false;
            if (acquire && Open.ContainsKey((channel, protocol)))
                Open[(channel, protocol)] = new(channel, protocol, Store.Now + 1801, true);
            return true;
        }
    }
    public static void Result(long channel, string protocol, int status, int cooldown = 15)
    {
        lock (Gate)
        {
            var k = (channel, protocol);
            if (status == 499)
            {
                if (Open.TryGetValue(k, out var trial) && trial.Testing) Open[k] = trial with { RetryAt = Store.Now, Testing = false };
                return;
            }
            if (status >= 500 || status == 429)
            {
                if ((Failures[k] = Failures.GetValueOrDefault(k) + 1) >= 3) Open[k] = new(channel, protocol, Store.Now + cooldown, false);
            }
            else { Failures.Remove(k); Open.Remove(k); }
        }
    }
}

sealed partial class Store
{
    public Target[] Targets(long id = 0) => Read("""
        SELECT c.id,c.name,c.base_url,c.secret,coalesce((SELECT b.upstream FROM channel_models b
          WHERE b.channel_id=c.id ORDER BY priority DESC,model_id LIMIT 1),''),c.protocols,c.health_url,c.capability_revision
        FROM channels c WHERE ($p0=0 AND enabled AND health_url IS NOT NULL) OR c.id=$p0
        """, r => new Target(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), Str(r, 6), r.GetInt64(7)), id);
    public string ProbeModel(long channel, string protocol) => Read("""
        SELECT upstream FROM channel_models WHERE channel_id=$p0 AND
        (protocols='' OR instr(','||protocols||',',','||$p1||',')>0)
        ORDER BY priority DESC,model_id LIMIT 1
        """, r => r.GetString(0), channel, protocol).FirstOrDefault() ?? "";
    public void ProbeResult(Probe p) => Run("INSERT OR REPLACE INTO probes(channel,protocol,created,status,latency,detail,diagnostic) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)", p.Channel, p.Protocol, p.Created, p.Status, p.Latency, p.Detail, p.Diagnostic?.Serialize());
    public Probe[] Probes() => Read("SELECT channel,protocol,created,status,latency,detail,diagnostic FROM probes ORDER BY created DESC",
        r => new Probe(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt32(3), r.GetInt64(4), r.GetString(5), ProbeDiagnostic.Parse(Str(r, 6))));
}

static class Diagnostics
{
    public static async Task<string[]> Discover(Target target, HttpClient http, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var request = new HttpRequestMessage(HttpMethod.Get, target.BaseUrl + "/models");
        if (target.Secret != "") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Secret);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new ArgumentException("Model discovery HTTP " + (int)response.StatusCode);
        await response.Content.LoadIntoBufferAsync(4194304, timeout.Token);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw new ArgumentException("Invalid model list.");
        return data.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            .Select(x => x.GetProperty("id").GetString()!).Where(x => x.Length is > 0 and <= 256 && !x.Any(char.IsControl)).Distinct().Take(1000).ToArray();
    }
    public static async Task<Probe[]> Run(string path, ProbeInput input, HttpClient client, long actor, CancellationToken ct)
    {
        Target target;
        using (var db = new Store(path))
        {
            target = db.Targets(input.Channel).SingleOrDefault() ?? throw new KeyNotFoundException();
            db.Audit(actor, "probe", target.Id);
        }
        var configured = Capabilities.Expand(target.Protocols);
        if (!configured.Any(Capabilities.Names.Contains))
            foreach (var family in Capabilities.Families.Keys)
                if (!configured.Contains("!" + family)) configured.Add(family);
        string[] checks = input.Suite switch
        {
            "full" => Capabilities.Definitions.Values.Where(d => d.Probe == null && d.Id != "stateful" && !configured.Contains("!" + d.Id) &&
                (configured.Contains(d.Parent ?? d.Id) ||
                 d.Id == "count" && configured.Contains("messages"))).Select(d => d.Id).ToArray(),
            null or "light" => [input.Protocol ?? "health"],
            _ => throw new ArgumentException("Unknown suite.")
        };
        List<Probe> results = [];
        foreach (string check in checks)
        {
            if (check is not ("health" or "models") && (!Capabilities.Definitions.TryGetValue(check, out var def) || def.Probe == "manual"))
                throw new ArgumentException("Unsupported probe.");
            ct.ThrowIfCancellationRequested();
            using (var db = new Store(path))
                target = target with { Model = db.ProbeModel(target.Id, check == "compact-v2" ? "responses" : check.Split('-')[0]) };
            var row = await Check(target, check, client, ct);
            using var store = new Store(path);
            store.ProbeResult(row);
            results.Add(row);
        }
        return results.ToArray();
    }

    internal static async Task<Probe> Check(Target t, string check, HttpClient client, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timer.CancelAfter(TimeSpan.FromSeconds(check == "health" ? 5 : 35));
        var first = await Attempt(t, check, client, stop, timer.Token, clock, false);
        if (check == "compact-v2" && first.Diagnostic is
            { Source: "http", HttpStatus: 502 or 503 or 504 } or { Source: "connection", HttpStatus: null })
        {
            // Keep both attempts under the same deadline and never retry a truncated result.
            try { await Task.Delay(300, timer.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return first; }
            var next = await Attempt(t, check, client, stop, timer.Token, clock, false);
            string cause = first.Diagnostic.HttpStatus is int status ? $"HTTP {status}" : "connection failure";
            string detail = $"Retried after {cause}. {next.Detail}";
            return next with { Detail = detail, Diagnostic = next.Diagnostic is { } d ? d with { Summary = detail } : null };
        }
        // Only retry cheap, stateless base probes. A different error is not proof of incompatibility.
        if (first.Diagnostic is not { Source: "http", Kind: "unknown", HttpStatus: 400 } failure ||
            check is not ("messages" or "chat" or "responses") ||
            failure.Code == "model_not_found" || failure.ErrorType == "model_not_found") return first;
        var retry = await Attempt(t, check, client, stop, timer.Token, clock, true);
        bool repeated = failure.Field != null && retry.Diagnostic is { HttpStatus: 400, Kind: "unknown" } second &&
            second.Field == failure.Field && second.Summary == failure.Summary;
        var diagnostic = failure with { Kind = repeated ? "incompatible" : "unknown",
            RetryStatus = retry.Diagnostic is null ? retry.Status : retry.Diagnostic.HttpStatus,
            Summary = failure.Summary + (repeated ? ". Minimal request rejected for the same reason" :
                retry.Detected == "yes" ? ". Minimal request succeeded" : ". Retest inconclusive") };
        return first with { Diagnostic = diagnostic, Detail = diagnostic.Summary, Latency = clock.ElapsedMilliseconds };
    }

    static async Task<Probe> Attempt(Target t, string check, HttpClient client, CancellationToken stop,
        CancellationToken ct, Stopwatch clock, bool minimal)
    {
        int? http = null;
        Probe Failure(int status, ProbeDiagnostic diagnostic) =>
            new(t.Id, check, Store.Now, status, clock.ElapsedMilliseconds, diagnostic.Summary, diagnostic);
        Probe Record(int status, string detail) => status is >= 200 and < 300
            ? new(t.Id, check, Store.Now, status, clock.ElapsedMilliseconds, detail)
            : Failure(status, ProbeDiagnostic.Local(detail.Contains("usage") ? "usage" :
                check == "ws" ? "ws" : detail == "no binding" ? "config" : "format", detail, http));
        try
        {
            string protocol = check is "stateful" or "compact-v2" ? "responses" : check.Split('-')[0];
            bool stream = check.EndsWith("-stream", StringComparison.Ordinal);
            var search = Capabilities.Definitions.GetValueOrDefault(check)?.Search;
            bool tools = check.EndsWith("-tools", StringComparison.Ordinal);
            using var req = new HttpRequestMessage();
            if (protocol == "health") req.RequestUri = new Uri(new Uri(t.BaseUrl), t.Health ?? "/health");
            else
            {
                if (protocol is "messages" or "count")
                {
                    if (t.Secret != "") req.Headers.Add("x-api-key", t.Secret);
                    req.Headers.Add("anthropic-version", "2023-06-01");
                }
                else if (t.Secret != "") req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.Secret);
                if (protocol == "models") req.RequestUri = new Uri(t.BaseUrl + "/models");
                else
                {
                    if (t.Model == "") return Record(400, "no binding");
                    var body = new JsonObject { ["model"] = t.Model };
                    var prompt = check == "compact-v2" ? "Remember project ORBIT-742. The next task is to update the launch checklist in docs/flight.md. Acknowledge only." :
                        search == "web" ? "Search the web once for the official SQLite website. Return only its URL." :
                        search == "tool" ? "Use tool search to find lookup_station for train stations. Do not run the discovered tool." :
                        tools ? "Call ping twice, once for each of A and B." : "Reply OK";
                    var input = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt });
                    if (check == "compact-v2")
                    {
                        input.Add((JsonNode)new JsonObject { ["role"] = "assistant", ["content"] = "Noted the project and the pending checklist update." });
                        input.Add((JsonNode)new JsonObject { ["type"] = "compaction_trigger" });
                        body["store"] = false;
                    }
                    if (protocol is "responses" or "compact" or "ws") body["input"] = input;
                    else body["messages"] = input;
                    if (protocol is not ("count" or "compact"))
                    {
                        body[protocol is "responses" or "ws" ? "max_output_tokens" : "max_tokens"] = check == "compact-v2" ? 1024 : 128;
                        body["stream"] = stream || protocol == "ws";
                    }
                    if (search != null)
                    {
                        body[protocol == "responses" ? "max_output_tokens" : "max_tokens"] = 1024;
                        SearchChecks.Configure(body, protocol == "messages", search == "web");
                    }
                    if (minimal)
                    {
                        body.Remove("stream");
                        if (protocol == "responses")
                        {
                            body["input"] = prompt;
                            body["store"] = false;
                        }
                        else if (protocol == "messages")
                            input[0]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt });
                    }
                    if (check == "stateful")
                    {
                        body["store"] = true;
                        using var first = new HttpRequestMessage(HttpMethod.Post, t.BaseUrl + "/responses");
                        first.Headers.Authorization = req.Headers.Authorization;
                        first.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, Wire.Default.JsonObject));
                        first.Content.Headers.ContentType = new("application/json");
                        using var saved = await client.SendAsync(first, HttpCompletionOption.ResponseHeadersRead, ct);
                        http = (int)saved.StatusCode;
                        if (!saved.IsSuccessStatusCode) return Failure(http.Value, (await ProbeDiagnostic.Read(saved, ct)) with { Source = "store" });
                        await saved.Content.LoadIntoBufferAsync(4194304, ct);
                        using var doc = JsonDocument.Parse(await saved.Content.ReadAsByteArrayAsync(ct));
                        if (!doc.RootElement.TryGetProperty("id", out var id) || string.IsNullOrWhiteSpace(id.GetString())) return Record(422, "missing id");
                        body["previous_response_id"] = id.GetString();
                        body["store"] = false;
                    }
                    if (stream && protocol == "chat") body["stream_options"] = new JsonObject { ["include_usage"] = true };
                    if (tools)
                    {
                        var tool = new JsonObject
                        {
                            ["name"] = "ping",
                            ["description"] = "Return the provided label",
                            [protocol == "chat" ? "parameters" : "input_schema"] = JsonNode.Parse("""{"type":"object","properties":{"label":{"type":"string"}},"required":["label"]}""")
                        };
                        body["tools"] = new JsonArray(protocol == "chat" ? new JsonObject { ["type"] = "function", ["function"] = tool } : tool);
                    }
                    if (protocol == "ws")
                    {
                        var dest = new Destination(t.Name, t.BaseUrl, t.Secret, t.Model, 0, 0, 0, t.Id, 0, 1, 30, false, new());
                        using var socket = ResponsesSocket.Client(dest, null);
                        socket.Options.CollectHttpResponseDetails = true;
                        try { await socket.ConnectAsync(ResponsesSocket.Endpoint(dest), ct); }
                        catch (WebSocketException)
                        {
                            int handshake = (int)socket.HttpStatusCode;
                            if (handshake >= 400) return Failure(handshake, ProbeDiagnostic.Describe(handshake, source: "handshake"));
                            return Failure(502, ProbeDiagnostic.Local("handshake", "WebSocket handshake failed"));
                        }
                        body["type"] = "response.create";
                        for (int i = 0; i < 2; i++)
                        {
                            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(body, Wire.Default.JsonObject), WebSocketMessageType.Text, true, ct);
                            while (true)
                            {
                                using var doc = JsonDocument.Parse(await ResponsesSocket.Receive(socket, ct));
                                var frame = doc.RootElement;
                                var type = frame.GetProperty("type").GetString();
                                if (type is "response.failed" or "error" or "response.incomplete")
                                    return Failure(502, ProbeDiagnostic.Describe(null, frame, "ws"));
                                if (type != "response.completed") continue;
                                if (!frame.GetProperty("response").TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object || !usage.TryGetProperty("input_tokens", out _) || !usage.TryGetProperty("output_tokens", out _)) return Record(422, "missing usage");
                                if (i == 0)
                                {
                                    if (!frame.GetProperty("response").TryGetProperty("id", out var id) || string.IsNullOrWhiteSpace(id.GetString())) return Record(422, "missing continuation id");
                                    body["previous_response_id"] = id.GetString();
                                }
                                break;
                            }
                        }
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                        return Record(200, "two turns + usage");
                    }
                    req.Method = HttpMethod.Post;
                    req.RequestUri = new Uri(t.BaseUrl + (protocol switch { "chat" => "/chat/completions", "count" => "/messages/count_tokens", "compact" => "/responses/compact", _ => "/" + protocol }));
                    req.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, Wire.Default.JsonObject));
                    req.Content.Headers.ContentType = new("application/json");
                }
            }
            using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            int status = (int)response.StatusCode;
            http = status;
            if (!response.IsSuccessStatusCode) return Failure(status, await ProbeDiagnostic.Read(response, ct));
            if (check == "health") return Record(status, "HTTP");
            using var buffer = new MemoryStream();
            using var source = await response.Content.ReadAsStreamAsync(ct);
            var bytes = new byte[16384];
            int n;
            while ((n = await source.ReadAsync(bytes, ct)) > 0)
            {
                if (buffer.Length + n > 4194304) return Record(413, "probe response too large");
                buffer.Write(bytes, 0, n);
            }
            if (!stream && protocol != "models")
            {
                using var parsed = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
                var root = parsed.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return Record(422, "Expected a JSON object");
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    return Failure(422, ProbeDiagnostic.Describe(status, root, "format"));
                if (check == "compact-v2")
                {
                    var state = root.TryGetProperty("status", out var value) ? value.GetString() : null;
                    if (state == "incomplete" && root.TryGetProperty("incomplete_details", out var details) &&
                        details.ValueKind == JsonValueKind.Object && details.TryGetProperty("reason", out var reason) &&
                        reason.GetString() == "max_output_tokens")
                        return Failure(422, new ProbeDiagnostic("format", "truncated", "Compaction truncated at max_output_tokens", status));
                    if (state != "completed") return Record(422, "Compaction did not report completed status");
                    if (!root.TryGetProperty("output", out var items) || items.ValueKind != JsonValueKind.Array ||
                        !items.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.Object &&
                            i.TryGetProperty("type", out var kind) && kind.GetString() == "compaction" &&
                            i.TryGetProperty("encrypted_content", out var data) && !string.IsNullOrWhiteSpace(data.GetString())))
                        return Record(422, "missing compaction item");
                }
                if (search != null)
                    return SearchChecks.Confirmed(root, protocol == "messages", search == "web")
                        ? Record(status, "Search result verified") : Record(422, "No successful search result for the requested target");
            }
            if (check == "stateful")
            {
                using var followup = JsonDocument.Parse(buffer.ToArray());
                if (!followup.RootElement.TryGetProperty("id", out var nextId) || string.IsNullOrWhiteSpace(nextId.GetString()))
                    return Record(422, "missing follow-up id");
            }
            if (stream && response.Content.Headers.ContentType?.MediaType != "text/event-stream") return Record(422, "expected SSE");
            if (protocol == "models" || tools)
            {
                using var doc = JsonDocument.Parse(buffer.ToArray());
                if (!tools) return doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array ? Record(status, "models") : Record(422, "invalid list");
                var calls = protocol == "chat" ? doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("tool_calls").GetArrayLength() :
                    doc.RootElement.GetProperty("content").EnumerateArray().Count(c => c.GetProperty("type").GetString() == "tool_use");
                return Record(calls >= 2 ? status : 422, "calls: " + calls);
            }
            var meter = new Meter { Request = "", Protocol = protocol };
            using var observer = new UsageObserver(stream, clock, meter);
            observer.Append(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)); observer.Finish();
            return meter.Input != null && meter.Output != null && !meter.Incomplete && !meter.Uncertain ? Record(status, "usage") : Record(422, "usage missing or incomplete");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        { return Failure(504, ProbeDiagnostic.Local("timeout", "Probe timed out", http)); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        { return Failure(422, ProbeDiagnostic.Local(check == "ws" ? "ws" : "format", "Unexpected response format", http)); }
        catch (Exception e) when (e is not OperationCanceledException)
        { return Failure(502, ProbeDiagnostic.Local(check == "ws" ? "ws" : "connection", "Connection or transport failed", http)); }
    }
}
