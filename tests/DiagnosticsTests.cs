public class DiagnosticsTests
{
    [Fact]
    public async Task RedactionRetentionAndRecovery()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        string journal = Path.Combine(g.Data, "logs.db");
        void Configure(string settings) => File.WriteAllText(Path.Combine(g.Root, "chats.json"), settings);
        var cid = g.Add("channels", ("name", "Local"), ("baseUrl", mock.Url), ("secret", Secret));
        var mid = g.Add("models", ("name", "Coding"), ("inputPrice", 1000000), ("outputPrice", 2000000));
        var key = g.Key(g.Add("users", ("name", "Viewer"), ("unlimited", true)), "Local");
        g.Manage("bindings", Obj(("modelId", mid), ("channelId", cid), ("upstream", "actual-model")));
        string Call()
        {
            var body = Obj(("model", "Coding"), ("messages", new JsonArray(Obj(("role", "user"), ("content", "body-canary")))));
            using var result = g.Open("/v1/chat/completions?private=query-canary", key, body);
            Assert.Equal(Upstream.Ok, Gateway.Read(result));
            return result.Headers.GetValues("X-Request-Id").Single();
        }
        void Redacted(string text)
        {
            CheckRedaction(text, Secret, key, g.Admin, "body-canary", "query-canary");
        }
        JsonNode Report() => g.Call("/api/diagnostics", g.Admin);
        g.Raw("/api/diagnostics", status: 401);
        g.Raw("/api/overview", status: 401);
        var id = Call();
        JsonNode Filtered() => g.Call("/api/diagnostics?request-id=" + id, g.Admin);
        await Until(() => Filtered().Items("rows").Count == 2);
        var rows = Filtered().Items("rows");
        Assert.Equal(new[] { "inference", "attempt" }, rows.Select(x => x!.Text("kind")));
        Assert.Equal(20, rows[0]!.Number("cost"));
        Assert.Equal("Viewer", rows[0]!.Text("user"));
        Assert.Equal(200, g.Call("/api/attempts/" + id, g.Admin)[0]!.Number("status"));
        JsonArray Logs(params string[] args) => g.Command(["logs", .. args, "--json"]).AsArray();
        var saved = Assert.Single(Logs("--user", "Viewer", "--model", "Coding", "--channel", cid.ToString(), "--status", "200", "--kind", "inference", "--since", "1h"));
        Assert.True(JsonNode.DeepEquals(rows[0], saved));
        Assert.True(Logs("export", "--limit", "1")[0]!.Number("id") > 0);
        Assert.Equal(1, Logs("latency", "--group-by", "user")[0]!.Number("count"));
        Assert.Equal(1, Logs("concurrency")[0]!.Number("peak"));
        Assert.Equal("401", Logs("top", "errors")[0]!.Text("label"));
        Assert.Empty(Logs("--slow", "1h"));
        Assert.Contains("inference POST", g.Cli("logs", "--request-id", id));
        var export = g.Cli("logs", "export", "--format", "jsonl");
        Redacted(export);
        Assert.True(export.Split('\n').Select(x => JsonNode.Parse(x)).ToArray().Length >= 4);
        Assert.Equal(0, Filtered().Number("dropped"));
        Assert.Equal(0L, Sql(g.Db, "select count(*) from attempts"));
        Assert.Equal(1L, Sql(g.Db, "select count(*) from usage_logs"));
        Assert.Equal("wal", Sql(journal, "pragma journal_mode"));
        Sql(journal, "update events set created=0 where kind='system'");
        g.Stop();
        await g.Start();
        await Until(() => Report().Flag("available"));
        Assert.Single(g.Call("/api/attempts/" + id, g.Admin).AsArray());
        Assert.Equal(0L, Sql(journal, "select count(*) from events where created=0"));
        g.Stop();

        var archive = Directory.CreateDirectory(Path.Combine(g.Root, "archive"));
        foreach (var file in Directory.GetFiles(g.Data, "logs.db*")) File.Move(file, Path.Combine(archive.FullName, Path.GetFileName(file)));
        Directory.CreateDirectory(journal);
        Configure("""{"logQueueCapacity":1}""");
        await g.Start();
        await Until(() => Report().Number("failures") > 0);
        Call();
        await Until(() => Report().Number("dropped") > 0);
        Assert.False(Report().Flag("available"));
        Assert.Equal(new long[] { 20, 20 }, g.Overview().Items("logs").Select(x => x!.Number("cost")));
        Directory.Delete(journal);
        await Until(() => Report().Flag("available"));
        g.Overview();
        await Until(() => Report().Items("rows").Count > 0);
        g.Stop();

        Configure("""{"logDetailed":true}""");
        await g.Start();
        var request = Call();
        await Until(() => g.Server.Lines.Any(line => line.Contains(request) && line.Contains("cost_micro=20")));
        var text = string.Join('\n', g.Server.Lines);
        Redacted(text);
        Assert.Contains("POST /v1/chat/completions", text);
        g.Stop();
        Assert.Equal(2L, Sql(journal, "pragma auto_vacuum"));
        Sql(journal, """
            with recursive nums(x) as (values(1) union all select x+1 from nums where x<3000)
            insert into events(created,kind,status,ms,request,user,model,channel,channel_id,data)
            select created,kind,status,ms,request,user,model,channel,channel_id,data from nums,
            (select * from events order by id desc limit 1)
            """);
        long Pages() => (long)Sql(journal, "pragma page_count")!;
        Assert.True(Pages() > 256);
        Configure("""{"logMaxMiB":1,"logFormat":"json"}""");
        await g.Start();
        await Until(() => Pages() <= 256, 20);
        using (var follow = g.Launch("logs", "-f", "--json", "--limit", "1"))
        {
            await Until(() => !follow.Lines.IsEmpty);
            var next = Call();
            await Until(() => follow.Lines.Any(x => JsonNode.Parse(x)!["request"]?.ToString() == next));
        }
        g.Stop();
        await g.Start();
        var last = Call();
        JsonNode? Entry() => g.Server.Lines.Select(x => JsonNode.Parse(x)!["State"]).FirstOrDefault(x =>
            x?["Request"]?.ToString() == last && x?["Kind"]?.ToString() == "inference");
        await Until(() => Entry() != null);
        Assert.Equal(200, Entry()!.Number("Status"));
        Assert.Equal(20, Entry()!.Number("Cost"));
    }
}
