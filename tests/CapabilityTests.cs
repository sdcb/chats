public class CapabilityTests
{
    [Fact]
    public async Task RankByEvidenceWithoutRejectingNativeRequests()
    {
        using var g = new Gateway();
        await using var http = new Upstream();
        http.Handler = async (ctx, body) =>
        {
            if (body["vendor"] == null && body.Text("model") == "negative")
            {
                ctx.Response.StatusCode = 405;
                return;
            }
            await ctx.Response.WriteAsync("""{"usage":{"input_tokens":10,"output_tokens":2}}""");
        };
        await http.Start();
        await g.Start();
        var key = g.Key(g.Add("users", ("name", "Reader"), ("unlimited", true)));
        var mid = g.Add("models", ("name", "public"));
        long Add(string name, int priority)
        {
            var channel = g.Add("channels", ("name", name), ("baseUrl", http.Url));
            g.Add("bindings", ("channelId", channel), ("modelId", mid), ("priority", priority), ("upstream", name));
            return channel;
        }
        void Probe(string name, long channel)
        {
            var rev = g.Overview().Items("channels").Single(x => x!.Number("id") == channel)!.Number("revision");
            var raw = System.Text.Encoding.UTF8.GetString(g.Raw("/api/channels/probe", g.Admin, Obj(("channel", channel),
                ("revision", rev), ("baseUrl", http.Url), ("models", new JsonArray(name)), ("checks", new JsonArray("responses")))));
            var receipt = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)
                .Single(x => x["result"] != null).Text("receipt");
            g.Manage("channels", Obj(("id", channel), ("revision", rev), ("name", name), ("baseUrl", http.Url),
                ("reviews", new JsonArray(Obj(("model", name), ("receipts", new JsonArray(receipt)))))));
        }
        void Policy(long id, string name, params string[] ids) =>
            g.Manage("channels", Obj(("id", id), ("name", name), ("baseUrl", http.Url),
                ("capabilityList", new JsonArray(ids.Select(x => (JsonNode)x).ToArray()))));
        void ExpectRoute(string? name, bool background = false)
        {
            var vendor = Obj(("nested", new JsonArray("opaque", 42)));
            var prior = http.Seen.Count;
            g.Raw("/v1/responses", key, Obj(("model", "public"), ("background", background), ("vendor", vendor)), name == null ? 404 : 200);
            Assert.Equal(prior + (name == null ? 0 : 1), http.Seen.Count);
            if (name == null) return;
            Assert.Equal(name, http.Last.Body.Text("model"));
            Assert.True(JsonNode.DeepEquals(vendor, http.Last.Body["vendor"]));
        }
        var negative = Add("negative", 100);
        ExpectRoute("negative");
        Probe("negative", negative);
        ExpectRoute("negative");
        Assert.Single(g.Call("/v1/models", key).Items("data"));
        var unknown = Add("unknown", 20);
        ExpectRoute("unknown");
        var confirmed = Add("confirmed", 1);
        ExpectRoute("unknown");
        Probe("confirmed", confirmed);
        ExpectRoute("confirmed");
        ExpectRoute("unknown", true); // Neither route has verified background support.
        Policy(confirmed, "confirmed", "background");
        ExpectRoute("confirmed", true);
        Policy(negative, "negative", "responses");
        ExpectRoute("negative");
        Policy(negative, "negative", "!responses");
        ExpectRoute("confirmed");
        Policy(confirmed, "confirmed", "!responses", "background");
        ExpectRoute("unknown", true);
        Policy(unknown, "unknown", "!responses");
        ExpectRoute(null);
        ExpectRoute(null, true);
        Policy(negative, "negative");
        ExpectRoute("negative");
        Assert.Equal(0, g.Command("status").Number("inferenceSql"));
    }

    [Fact]
    public async Task DiscoveryAndScopedOverrides()
    {
        using var g = new Gateway();
        await using var http = new Upstream();
        bool throttle = false;
        http.Handler = async (ctx, body) =>
        {
            var path = ctx.Request.Path.Value!;
            if (ctx.Request.Method == "GET")
            {
                if (path != "/v1/models" || http.Last.Auth != "Bearer " + Secret) ctx.Response.StatusCode = 405;
                else await ctx.Response.WriteAsync("""{"data":[{"id":"one","other":"private"},{"id":"two"},{"id":"one"}]}""");
            }
            else if (path.EndsWith("/count_tokens")) ctx.Response.StatusCode = 405;
            else if (path.EndsWith("/compact") && Volatile.Read(ref throttle)) ctx.Response.StatusCode = 429;
            else await http.Respond(ctx, body, body["stream"]?.GetValue<bool>() == true);
        };
        await http.Start();
        await g.Start();
        var key = g.Key(g.Add("users", ("name", "Sample"), ("unlimited", true)));
        var config = Obj(("name", "Shared"), ("baseUrl", http.Url), ("secret", Secret), ("capabilityList", new JsonArray("responses", "messages", "count")));
        var cid = g.Manage("channels", config).Number("id");
        foreach (var name in new[] { "one", "two" })
        {
            var mid = g.Add("models", ("name", name));
            g.Manage("bindings", Obj(("modelId", mid), ("channelId", cid), ("upstream", name)));
        }
        JsonNode Api(string action, JsonNode? previous = null, int status = 200, JsonObject? overrides = null)
        {
            var data = Obj(("channel", cid), ("model", "one"), ("action", action));
            if (previous != null) data["revision"] = previous.Number("revision");
            if (overrides != null) data["overrides"] = overrides;
            return g.Call("/api/capabilities", g.Admin, data, status);
        }
        void Call(int status = 200, string path = "responses", string model = "one", JsonObject? extra = null) =>
            g.Raw("/v1/" + path, key, (extra ?? Obj()).With(("model", model)), status);
        JsonNode Row(JsonNode result, string id) => result.Items("rows").Single(x => x!.Text("id") == id)!;
        var initial = Api("discover");
        Assert.True(JsonNode.DeepEquals(initial["models"], new JsonArray("one", "two")));
        Assert.DoesNotContain("private", initial.ToJsonString());
        Call();
        Call(200, extra: Obj(("stream", true)));
        Call(200, extra: Obj(("previous_response_id", "other")));
        Call(200, extra: Obj(("background", true)));
        const string compact = "responses/compact";
        Call(200, compact);
        var probe = Api("probe", initial);
        Assert.Equal("yes", Row(probe, "compact").Text("detected"));
        Assert.Equal("no", Row(probe, "count").Text("detected"));
        Assert.Equal("unknown", Row(probe, "stateful").Text("detected"));
        Assert.True(Row(probe, "responses-stream").Flag("effective"));
        Call(200, compact);
        Api("apply", initial, 400);
        var saved = Api("apply", probe, overrides: Obj(("chat", "off")));
        Assert.False(Row(saved, "chat").Flag("effective"));
        Call(405, "messages/count_tokens");
        Call(200, compact);
        Call(200, compact, "two");
        Call(extra: Obj(("stream", true)));
        Volatile.Write(ref throttle, true);
        var uncertain = Api("probe", saved);
        Assert.Equal("unknown", Row(uncertain, "compact").Text("detected"));
        var again = Api("apply", uncertain);
        Assert.True(Row(again, "compact").Flag("effective"));
        Assert.False(Row(again, "chat").Flag("effective"));
        Volatile.Write(ref throttle, false);
        var binding = Obj(("modelId", g.Overview()["models"]![0]!["id"]), ("channelId", cid), ("upstream", "one"));
        g.Manage("bindings", binding.With(("capabilityList", new JsonArray("responses"))));
        Call(404, compact);
        Call();
        g.Manage("bindings", binding.With(("capabilityList", new JsonArray("background"))), 400);
        g.Manage("channels", config.With(("id", cid), ("secret", "changed")));
        Assert.Equal("unknown", Row(Api("read"), "compact").Text("detected"));
        Assert.Equal("off", Row(Api("read"), "chat").Text("override"));
    }
}
