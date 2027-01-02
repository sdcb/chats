public class SearchTests
{
    [Fact]
    public async Task HostedSearchRequiresEvidence()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        mock.Handler = async (ctx, body) =>
        {
            var type = body["tools"]![0]!.Text("type");
            string reply = (type, body.Text("model")) switch
            {
                ("web_search", "ok") => """{"output":[{"type":"web_search_call","status":"completed"}]}""",
                ("web_search_20250305", "ok") => """{"content":[{"type":"web_search_tool_result","content":[{"type":"web_search_result","url":"private-url"}]}]}""",
                ("tool_search", "ok") => """{"output":[{"type":"tool_search_call","execution":"server","status":"completed"},{"type":"tool_search_output","execution":"server","status":"completed","tools":[{"type":"namespace","tools":[{"name":"lookup_station"}]}]}]}""",
                ("tool_search_tool_regex_20251119", "ok") => """{"content":[{"type":"tool_search_tool_result","content":{"type":"tool_search_tool_search_result","tool_references":[{"type":"tool_reference","tool_name":"lookup_station"}]}}]}""",
                ("web_search_20250305", _) => """{"content":[{"type":"web_search_tool_result","content":{"type":"web_search_tool_result_error","error_code":"max_uses_exceeded"}}]}""",
                ("tool_search", _) => """{"output":[{"type":"tool_search_call","execution":"client","status":"completed"}]}""",
                ("tool_search_tool_regex_20251119", _) => """{"content":[{"type":"tool_search_tool_result","content":{"type":"tool_search_tool_search_result","tool_references":[{"type":"tool_reference","tool_name":"lookup_book"}]}}]}""",
                _ => """{"usage":{"input_tokens":1,"output_tokens":2}}"""
            };
            await ctx.Response.WriteAsync(reply);
        };
        await mock.Start();
        await g.Start();
        var checks = new JsonArray("responses-web-search", "responses-tool-search", "messages-web-search", "messages-tool-search");
        var raw = System.Text.Encoding.UTF8.GetString(g.Raw("/api/channels/probe", g.Admin,
            Obj(("baseUrl", mock.Url), ("secret", Secret), ("models", new JsonArray("ok", "ignored")), ("checks", checks))));
        CheckRedaction(raw, Secret, "private-url");
        var results = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => JsonNode.Parse(x)!).Where(e => e["result"] != null).ToArray();
        Assert.Equal(8, results.Length);
        Assert.Equal(8, mock.Seen.Count);
        foreach (var evt in results)
            Assert.Equal(evt.Text("model") == "ok" ? "yes" : "unknown", evt["result"]!.Text("detected"));
        foreach (var req in mock.Seen)
        {
            var tool = req.Body["tools"]![0]!;
            switch (tool.Text("type"))
            {
                case "web_search_20250305": Assert.Equal(1, tool.Number("max_uses")); break;
                case "tool_search": Assert.True(req.Body["tools"]![1]!["tools"]![0]!.Flag("defer_loading")); break;
                case "tool_search_tool_regex_20251119": Assert.True(req.Body["tools"]![1]!.Flag("defer_loading")); break;
            }
        }
    }

    [Fact]
    public async Task PreferVerifiedSearchAndRespectManualOff()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = g.Key(g.Add("users", ("name", "Viewer"), ("unlimited", true)));
        var mid = g.Add("models", ("name", "demo"));
        long Bind(string name, int priority, JsonArray caps)
        {
            var id = g.Add("channels", ("name", name), ("baseUrl", mock.Url), ("secret", Secret), ("capabilityList", caps));
            g.Add("bindings", ("modelId", mid), ("channelId", id), ("upstream", name), ("priority", priority));
            return id;
        }
        var basic = Bind("basic", 100, new JsonArray("responses", "messages"));
        void Send(string type, string expected, string? execution = null, string protocol = "responses", int status = 200)
        {
            var tool = Obj(("type", type), ("execution", execution), ("vendor", "keep"));
            g.Raw("/v1/" + protocol, key, Obj(("model", "demo"), ("tools", new JsonArray(tool))), status);
            if (status == 200)
            {
                Assert.Equal(expected, mock.Last.Body.Text("model"));
                Assert.Equal("keep", mock.Last.Body["tools"]![0]!.Text("vendor"));
            }
        }
        Send("web_search", "basic");
        var data = Obj(("channel", basic), ("model", "basic"));
        var rev = g.Call("/api/capabilities", g.Admin, data.With(("action", "read"))).Number("revision");
        g.Call("/api/capabilities", g.Admin, data.With(("action", "apply"), ("revision", rev),
            ("overrides", Obj(("responses-web-search", "off")))));
        Send("web_search", "", status: 404);
        Bind("search", 1, new JsonArray("responses", "messages", "responses-web-search", "responses-tool-search",
            "messages-web-search", "messages-tool-search"));
        Send("web_search", "search");
        Send("tool_search", "search");
        Send("tool_search", "basic", "client");
        Send("function", "basic");
        Send("web_search_20250305", "search", protocol: "messages");
        Send("tool_search_tool_bm25_20251119", "search", protocol: "messages");
    }
}
