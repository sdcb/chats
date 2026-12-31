public class CapabilityTests
{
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
            if (action == "apply") data["accept"] = true;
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
        Call(404, extra: Obj(("stream", true)));
        Call(404, extra: Obj(("previous_response_id", "other")));
        Call(404, extra: Obj(("background", true)));
        const string compact = "responses/compact";
        Call(404, compact);
        var probe = Api("probe", initial);
        Assert.Equal("yes", Row(probe, "compact").Text("detected"));
        Assert.Equal("no", Row(probe, "count").Text("detected"));
        Assert.Equal("unknown", Row(probe, "stateful").Text("detected"));
        Assert.True(Row(probe, "responses-stream").Flag("proposed"));
        Call(404, compact);
        Api("apply", initial, 400);
        var saved = Api("apply", probe, overrides: Obj(("chat", "off")));
        Assert.False(Row(saved, "chat").Flag("effective"));
        Call(404, "messages/count_tokens");
        Call(200, compact);
        Call(404, compact, "two");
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
    }
}
