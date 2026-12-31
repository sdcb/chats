using System.Collections.Concurrent;
public class DraftTests
{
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
            g.Raw("/v1/responses/compact", key, req, 404);
            foreach (var kind in new[] { "compaction_trigger", "compaction" })
                g.Raw("/v1/responses", key, req.With(("input", new JsonArray(Obj(("type", kind))))), name == "alpha" ? 200 : 404);
        }
    }
}
