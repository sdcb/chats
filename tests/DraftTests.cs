using System.Collections.Concurrent;
public class DraftTests
{
    [Fact]
    public async Task SafeProbeDiagnosticsAndIndependentCount()
    {
        using var g = new Gateway();
        await using var server = new Upstream();
        int messages = 0, chat = 0;
        server.Socket = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        server.Handler = async (ctx, body) =>
        {
            string path = ctx.Request.Path.Value!;
            if (path.EndsWith("/count_tokens")) { await ctx.Response.WriteAsync("""{"input_tokens":9}"""); return; }
            if (body["stream"]?.GetValue<bool>() == true)
            {
                ctx.Response.StatusCode = path.EndsWith("/messages") ? 429 : path.EndsWith("/responses") ? 503 : 401;
                await ctx.Response.WriteAsync(Secret);
                return;
            }
            if (body["tools"] != null) { await ctx.Response.WriteAsync("bad json " + Secret); return; }
            ctx.Response.StatusCode = 400;
            string code = "invalid_request_error", message = "private-id";
            if (path.EndsWith("/messages"))
            {
                Interlocked.Increment(ref messages);
                Assert.Equal(body["stream"] == null, body["messages"]![0]!["content"] is JsonArray);
                message = "field messages is required (request id private-id)";
            }
            else if (path.EndsWith("/compact")) code = "upstreamllmnotsupported";
            else if (path.EndsWith("/responses"))
            {
                if (body["input"] is JsonValue)
                {
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.WriteAsync("""{"usage":{"input_tokens":1,"output_tokens":2}}""");
                    return;
                }
            }
            else Interlocked.Increment(ref chat);
            await ctx.Response.WriteAsync(Obj(("error", Obj(("code", code), ("type", "invalid_request_error"),
                ("message", message + " " + Secret), ("param", "private-param")))).ToJsonString());
        };
        await server.Start();
        await g.Start();
        var checks = new JsonArray("messages", "count", "chat", "compact", "responses", "ws",
            "messages-stream", "chat-stream", "responses-stream", "chat-tools");
        var raw = System.Text.Encoding.UTF8.GetString(g.Raw("/api/channels/probe", g.Admin,
            Obj(("baseUrl", server.Url), ("secret", Secret), ("models", new JsonArray("demo")), ("checks", checks))));
        CheckRedaction(raw, Secret, "private-id", "private-param");
        var done = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)
            .Where(e => e["result"] != null).ToDictionary(e => e.Text("check"));
        JsonNode Result(string id) => done[id]["result"]!;
        JsonNode Diagnostic(string id) => Result(id)["diagnostic"]!;
        Assert.Equal(2, messages);
        Assert.Equal(2, chat);
        Assert.Equal("no", Result("messages").Text("detected"));
        Assert.Equal("incompatible", Diagnostic("messages").Text("kind"));
        Assert.Equal("messages", Diagnostic("messages").Text("field"));
        Assert.Equal(400, Diagnostic("messages").Number("retryStatus"));
        Assert.Equal("unknown", Result("chat").Text("detected"));
        Assert.Equal("unknown", Result("responses").Text("detected"));
        Assert.Equal(200, Diagnostic("responses").Number("retryStatus"));
        Assert.Equal("unsupported", Diagnostic("compact").Text("kind"));
        Assert.Equal("yes", Result("count").Text("detected"));
        Assert.Equal("rate", Diagnostic("messages-stream").Text("kind"));
        Assert.Equal("auth", Diagnostic("chat-stream").Text("kind"));
        Assert.Equal("service", Diagnostic("responses-stream").Text("kind"));
        Assert.Equal("format", Diagnostic("chat-tools").Text("source"));
        Assert.Equal(200, Diagnostic("chat-tools").Number("httpStatus"));
        Assert.Equal("handshake", Diagnostic("ws").Text("source"));
        Assert.Equal(403, Diagnostic("ws").Number("httpStatus"));
        var receipts = new JsonArray(done.Values.Select(e => e["receipt"]!.DeepClone()).ToArray());
        var cid = g.Manage("channels", Obj(("name", "Shared"), ("baseUrl", server.Url), ("secret", Secret),
            ("revision", 0), ("capabilityList", new JsonArray("chat", "messages", "responses", "compact")),
            ("reviews", new JsonArray(Obj(("model", "demo"), ("receipts", receipts)))))).Number("id");
        var saved = g.Call("/api/capabilities", g.Admin, Obj(("channel", cid), ("model", "demo"), ("action", "read")));
        CheckRedaction(saved.ToJsonString(), Secret, "private-id", "private-param");
        JsonNode Row(string id) => saved.Items("rows").Single(x => x!.Text("id") == id)!;
        Assert.True(JsonNode.DeepEquals(Diagnostic("messages"), Row("messages")["diagnostic"]));
        Assert.True(Row("messages").Flag("effective"));
        Assert.True(Row("chat").Flag("effective"));
        Assert.True(Row("compact").Flag("effective"));
        Assert.True(Row("count").Flag("effective"));
        var mid = g.Add("models", ("name", "demo"));
        g.Add("bindings", ("modelId", mid), ("channelId", cid), ("upstream", "demo"));
        var key = g.Key(g.Add("users", ("name", "Viewer"), ("unlimited", true)));
        server.Handler = (ctx, body) => server.Respond(ctx, body, false);
        g.Raw("/v1/messages", key, Obj(("model", "demo")));
        g.Raw("/v1/messages/count_tokens", key, Obj(("model", "demo")));
    }

    [Fact]
    public async Task CompactionNeedsCompletedSummaryAndRetriesOnlyTransientFailures()
    {
        using var g = new Gateway();
        await using var server = new Upstream();
        var calls = new ConcurrentDictionary<string, int>();
        server.Handler = async (ctx, body) =>
        {
            var model = body.Text("model");
            int n = calls.AddOrUpdate(model, 1, (_, old) => old + 1);
            if (model == "down" || (model == "recover" && n == 1))
            {
                ctx.Response.StatusCode = 502;
                return;
            }
            if (model == "limited") { ctx.Response.StatusCode = 429; return; }
            var result = Obj(("usage", Obj(("input_tokens", 80), ("output_tokens", 64))),
                ("output", new JsonArray(Obj(("type", "compaction"), ("encrypted_content", "fixture-private")))));
            if (model != "missing") result["status"] = model is "truncated" or "partial" ? "incomplete" : "completed";
            if (model == "truncated") result["incomplete_details"] = Obj(("reason", "max_output_tokens"));
            if (model == "empty") result["output"] = new JsonArray();
            await ctx.Response.WriteAsync(result.ToJsonString());
        };
        await server.Start();
        await g.Start();
        var models = new JsonArray("recover", "down", "limited", "truncated", "partial", "missing", "empty");
        var raw = System.Text.Encoding.UTF8.GetString(g.Raw("/api/channels/probe", g.Admin,
            Obj(("baseUrl", server.Url), ("secret", Secret), ("models", models), ("checks", new JsonArray("compact-v2")))));
        CheckRedaction(raw, Secret, "fixture-private");
        var done = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)
            .Where(e => e["result"] != null).ToDictionary(e => e.Text("model"), e => e["result"]!);
        Assert.Equal(models.Count, done.Count);
        foreach (var (model, result) in done)
        {
            Assert.Equal(model is "recover" or "down" ? 2 : 1, calls[model]);
            Assert.Equal(model == "recover" ? "yes" : "unknown", result.Text("detected"));
        }
        Assert.Contains("502", done["recover"].Text("detail"));
        Assert.Equal(502, done["down"].Number("status"));
        Assert.Equal("truncated", done["truncated"]["diagnostic"]!.Text("kind"));
        Assert.Equal(200, done["truncated"]["diagnostic"]!.Number("httpStatus"));
        Assert.Equal("unknown", done["partial"]["diagnostic"]!.Text("kind"));
        foreach (var req in server.Seen)
        {
            Assert.Equal("/v1/responses", req.Path);
            Assert.Equal(1024, req.Body.Number("max_output_tokens"));
            Assert.False(req.Body.Flag("store"));
            var input = req.Body.Items("input");
            Assert.Contains("ORBIT-742", input[0]!.Text("content"));
            Assert.Equal("assistant", input[1]!.Text("role"));
            Assert.Equal("compaction_trigger", input[^1]!.Text("type"));
        }
    }

    [Fact]
    public async Task StreamAndCommitReviewedModels()
    {
        using var g = new Gateway();
        await using var server = new Upstream();
        int active = 0, peak = 0;
        var triggers = new ConcurrentDictionary<string, bool>();
        string[] models = ["alpha", "beta"];
        server.Handler = async (ctx, body) =>
        {
            if (ctx.Request.Headers.Authorization != "Bearer " + Secret) { ctx.Response.StatusCode = 403; return; }
            if (ctx.Request.Method == "GET")
            {
                await ctx.Response.WriteAsync("""{"data":[{"id":"alpha"},{"id":"beta"}]}""");
                return;
            }
            lock (triggers) peak = Math.Max(peak, ++active);
            try
            {
                if (!server.Resume.Task.IsCompleted) await server.Resume.Task.WaitAsync(TimeSpan.FromSeconds(8));
                else await Task.Delay(80, ctx.RequestAborted);
                if (ctx.Request.Path.Value!.EndsWith("/compact")) { ctx.Response.StatusCode = 405; return; }
                var result = Obj(("usage", Obj(("input_tokens", 8), ("output_tokens", 3))));
                if (body["input"] is JsonArray { Count: > 0 } input && input[^1]?["type"]?.ToString() == "compaction_trigger")
                {
                    var model = body.Text("model");
                    triggers[model] = true;
                    result["status"] = "completed";
                    if (model == "alpha") result["output"] = new JsonArray(Obj(("type", "compaction"), ("encrypted_content", "mock-private-envelope")));
                }
                await ctx.Response.WriteAsync(result.ToJsonString());
            }
            finally { lock (triggers) active--; }
        };
        await server.Start();
        await g.Start();
        var draft = Obj(("baseUrl", server.Url), ("secret", Secret), ("channel", 0), ("revision", 0));
        const string discovery = "/api/channels/discover";
        Assert.True(JsonNode.DeepEquals(g.Call(discovery, g.Admin, draft), new JsonArray("alpha", "beta")));
        var request = draft.With(("models", new JsonArray("alpha", "beta")), ("checks", new JsonArray("responses", "compact-v2", "compact")));
        using var response = g.Open("/api/channels/probe", g.Admin, request);
        Assert.Contains("ndjson", response.Content.Headers.ContentType!.ToString());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var events = new List<JsonNode>();
        while (await reader.ReadLineAsync(timeout.Token) is string line)
        {
            Assert.False(line.Contains(Secret) || line.Contains("mock-private-envelope"));
            var evt = JsonNode.Parse(line)!;
            events.Add(evt);
            if (events.Count <= 3) Assert.Null(evt["result"]);
            if (events.Count == 3)
            {
                Assert.Empty(g.Overview().Items("channels"));
                server.Resume.SetResult();
            }
        }
        Assert.Equal(12, events.Count);
        Assert.InRange(peak, 1, 3);
        var done = events.Where(e => e["result"] != null).ToDictionary(e => (e.Text("model"), e.Text("check")));
        Assert.Equal(200, done[("alpha", "compact-v2")]["result"]!.Number("status"));
        Assert.Equal(422, done[("beta", "compact-v2")]["result"]!.Number("status"));
        Assert.Equal(models, triggers.Keys.Order());
        Assert.Empty(g.Overview().Items("channels"));
        var config = Obj(("name", "Shared"), ("baseUrl", server.Url), ("revision", 0), ("capabilityList", new JsonArray("responses")));
        var reviews = new JsonArray();
        foreach (var model in models)
        {
            var receipts = new JsonArray(done.Values.Where(e => e.Text("model") == model).Select(e => e["receipt"]!.DeepClone()).ToArray());
            reviews.Add(Obj(("model", model), ("receipts", receipts)));
        }
        g.Manage("channels", config.With(("reviews", reviews), ("secret", "other")), 400);
        Assert.Empty(g.Overview().Items("channels"));
        var cid = g.Manage("channels", config.With(("reviews", reviews), ("secret", Secret))).Number("id");
        var ch = g.Overview()["channels"]![0]!;
        Assert.True(JsonNode.DeepEquals(ch["reviewedModels"], request["models"]));
        var existing = Obj(("channel", cid), ("revision", ch["revision"]), ("baseUrl", server.Url));
        Assert.True(JsonNode.DeepEquals(g.Call(discovery, g.Admin, existing), request["models"]));
        g.Raw(discovery, g.Admin, existing.With(("baseUrl", server.Url + "/other")), 400);
        g.Manage("channels", config.With(("id", cid)), 400);
        var key = g.Key(g.Add("users", ("name", "Viewer"), ("unlimited", true)));
        foreach (var name in models)
        {
            var mid = g.Add("models", ("name", name));
            g.Manage("bindings", Obj(("modelId", mid), ("channelId", cid), ("upstream", name)));
            var req = Obj(("model", name));
            g.Raw("/v1/responses", key, req.With(("input", "hello")));
            g.Raw("/v1/responses/compact", key, req, 405);
            foreach (var kind in new[] { "compaction_trigger", "compaction" })
                g.Raw("/v1/responses", key, req.With(("input", new JsonArray(Obj(("type", kind))))), 200);
        }
    }
}
