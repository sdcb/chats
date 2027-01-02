using System.Text.RegularExpressions;

public class SmokeTests
{
    [Fact] public Task Embedded() => Exercise(false);
    [Fact(Explicit = true)] public Task External() => Exercise(true);

    [Fact]
    public async Task CurrencyDisplay()
    {
        using var g = new Gateway();
        await g.Start();
        var site = g.Call("/api/site");
        Assert.Equal("$", site.Text("currency"));
        Assert.Equal(6, site.Number("decimals"));
        g.Raw("/api/site", g.Admin, site.With(("currency", " ")), 400);
        g.Raw("/api/site", g.Admin, site.With(("decimals", 7)), 400);
        var before = Sql(g.Db, "SELECT sum(balance) FROM users");
        var next = g.Call("/api/site", g.Admin, site.With(("currency", "¤"), ("decimals", 0)));
        Assert.Equal("¤", g.Overview().Text("currency"));
        Assert.Equal(0, g.Overview().Number("decimals"));
        g.Raw("/api/site", g.Admin, site.With(("currency", "€")), 400);
        Assert.Equal("¤", g.Call("/api/site").Text("currency"));
        next.AsObject().Remove("currency");
        next.AsObject().Remove("decimals");
        g.Call("/api/site", g.Admin, next);
        g.Stop();
        g.Env["CHATS_CURRENCY__SYMBOL"] = "￥";
        await g.Start();
        var locked = g.Call("/api/site");
        Assert.True(locked.Flag("currencyLocked"));
        Assert.Equal("￥", g.Overview().Text("currency"));
        g.Call("/api/site", g.Admin, locked.With(("currency", "€"), ("decimals", 3)));
        g.Stop();
        g.Env.Remove("CHATS_CURRENCY__SYMBOL");
        await g.Start();
        Assert.Equal("¤", g.Overview().Text("currency"));
        Assert.Equal(3, g.Overview().Number("decimals"));
        Assert.Equal(before, Sql(g.Db, "SELECT sum(balance) FROM users"));
    }

    static async Task Exercise(bool external)
    {
        using var g = new Gateway(external: external);
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        using var home = g.Open("/");
        Assert.Equal("no-cache", home.Headers.CacheControl!.ToString());
        var html = Gateway.Read(home);
        Assert.Equal(html, g.Raw("/playground"));
        var assets = Regex.Matches(Encoding.UTF8.GetString(html), "\"(/assets/[^\"]+)\"");
        Assert.True(assets.Count >= 2);
        foreach (Match asset in assets)
        {
            using var r = g.Open(asset.Groups[1].Value);
            Assert.True(Gateway.Read(r).Length > 1000);
            Assert.Contains("immutable", r.Headers.CacheControl!.ToString());
        }
        foreach (var bad in new[] { "/v1/missing", "/api/nope", "/assets/missing.js", "/admin.key", "/data/chats.db" })
            g.Raw(bad, status: 404);
        var site = g.Call("/api/site");
        Assert.Equal("Chats", site.Text("brand"));
        g.Raw("/api/site", null, site, 401);
        g.Raw("/api/site", g.Admin, site.With(("baseUrl", "javascript:alert(1)")), 400);
        g.Raw("/api/site", g.Admin, site.With(("accent", "invalid")), 400);
        Assert.Equal(1, g.Call("/api/site", g.Admin, site).Number("revision"));
        g.Raw("/api/site", g.Admin, site, 400);
        g.Raw("/api/overview", status: 401);
        g.Raw("/v1/models", g.Admin, status: 401);
        Assert.Empty(g.Overview().Items("logs"));
        g.Manage("channels", Obj(("name", "broken"), ("baseUrl", "file:///invalid")), 400);
        var channel = Obj(("name", "Local"), ("baseUrl", mock.Url));
        var cid = g.Manage("channels", channel.With(("secret", Secret))).Number("id");
        g.Manage("channels", channel.With(("id", cid)));
        g.Manage("channels", channel, 409);
        var model = g.Add("models", ("name", "Coding"), ("inputPrice", 1000000), ("outputPrice", 2000000));
        var user = g.Add("users", ("name", "Developer"));
        var token = g.AsOwner(user, "keys", Obj(("name", "Test"), ("userId", user)));
        string key = token.Text("key");
        var overview = g.Overview().ToJsonString();
        Assert.False(overview.Contains(key) || overview.Contains(Secret));
        g.Raw("/api/overview", key, status: 401);
        Assert.Empty(g.Call("/v1/models", key).Items("data"));
        g.Manage("bindings", Obj(("modelId", model), ("channelId", cid), ("upstream", "actual-model"), ("priority", 100)));
        Assert.Equal("Coding", g.Call("/v1/models", key)["data"]![0]!.Text("id"));
        const string chat = "/v1/chat/completions";
        var req = JsonNode.Parse("""{"model":"Coding","messages":[{"role":"user","content":"Hi"}],"vendor":{"new_field":[1,false]}}""")!;
        g.Raw(chat, key, req, 402);
        g.Manage("credit", Obj(("userId", user), ("amount", 1000000)));
        g.Raw(chat, key, Obj(("model", "unknown")), 404);
        foreach (var invalid in new[] { """{"model":"a","model":"b"}""", "{" })
        {
            using var post = g.Request(chat, key);
            post.Method = HttpMethod.Post;
            post.Content = new StringContent(invalid, Encoding.UTF8, "application/json");
            using var rejected = g.Send(post, 400);
        }
        Assert.Equal(Upstream.Ok, g.Raw(chat, key, req));
        Assert.Equal(chat, mock.Last.Path);
        Assert.Equal("Bearer " + Secret, mock.Last.Auth);
        Assert.True(JsonNode.DeepEquals(mock.Last.Body, req.With(("model", "actual-model"))));
        using (var busy = g.Open(chat, key, req.With(("mode", "busy")), 429))
        {
            Assert.Equal("2", busy.Headers.RetryAfter!.ToString());
            Assert.Equal(Upstream.Error, Encoding.UTF8.GetString(Gateway.Read(busy)));
        }
        var stream = req.With(("stream", true));
        using (var pause = g.Open(chat, key, stream.With(("mode", "pause"))))
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var source = await pause.Content.ReadAsStreamAsync(cts.Token);
            using var data = new MemoryStream();
            var first = new byte[6];
            await source.ReadExactlyAsync(first, cts.Token);
            Assert.Equal("data: ", Encoding.ASCII.GetString(first));
            mock.Resume.SetResult();
            data.Write(first);
            await source.CopyToAsync(data, cts.Token);
            Assert.Equal(Upstream.Stream, data.ToArray());
        }
        var state = g.Overview();
        Assert.NotNull(state["logs"]![0]!["ttftMs"]);
        Assert.Equal(new long[] { 10, 0, 20 }, state.Items("logs").Select(r => r!.Number("cost")));
        Assert.Equal(999970, state["users"]![1]!.Number("balance"));
        Assert.Equal(999970, state.Items("ledger").Sum(r => r!.Number("delta")));
        Assert.Equal(3, state.Items("hours").Sum(r => r!.Number("requests")));
        Assert.Equal(1, state.Items("hours").Sum(r => r!.Number("errors")));
        Assert.Equal(Upstream.Stream, g.Raw(chat, key, stream));
        var large = g.Raw(chat, key, req.With(("mode", "large")));
        Assert.True(large.AsSpan(0, 1100000).IndexOfAnyExcept((byte)' ') < 0);
        Assert.Equal(Upstream.Ok, large[1100000..]);
        using (var cancel = g.Open(chat, key, stream.With(("mode", "cancel"))))
            Assert.Equal(':', (char)cancel.Content.ReadAsStream().ReadByte());
        await mock.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Parallel.ForEachAsync(Enumerable.Range(0, 24), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },
            async (_, _) => Assert.Equal(Upstream.Ok, await g.Fetch(chat, key, req)));
        state = g.Overview();
        Assert.Equal(999960 - 24 * 20, state["users"]![1]!.Number("balance"));
        Assert.Equal(30, state.Items("logs").Count);
        Assert.Contains(state.Items("logs"), row => row!.Number("status") == 499);
        g.Manage("channels", channel.With(("id", cid), ("enabled", false)));
        g.Raw(chat, key, req, 404);
        g.AsOwner(user, "revoke", Obj(("id", token["id"])));
        g.Raw("/v1/models", key, status: 401);
        var admin = g.Admin;
        var report = g.Command("doctor");
        Assert.True(report.Flag("healthy"));
        Assert.Equal(0, report.Number("balanceMismatches"));
        Assert.Equal(1, report.Number("missingUsage"));
        g.Cli("db", "backup", "copy.db");
        Assert.NotEqual(0, g.Run("db", "backup", "copy.db").ExitCode);
        var copy = Path.Combine(g.Root, "copy.db");
        Assert.Equal(30L, Sql(copy, "select count(*) from usage_logs"));
        Assert.Equal("ok", Sql(copy, "pragma integrity_check"));
        g.Stop();
        g.Cli("db", "migrate");
        await g.Start();
        Assert.True(admin == g.Admin);
        Assert.Equal(30, g.Overview().Items("logs").Count);
        g.Stop();
        Assert.Equal(6L, Sql(g.Db, "select count(*) from schema_migrations"));
        Assert.Equal("ok", Sql(g.Db, "pragma integrity_check"));
        Assert.Null(Sql(g.Db, "pragma foreign_key_check"));
        var other = Directory.CreateDirectory(Path.Combine(g.Root, "other")).FullName;
        var legacy = Path.Combine(other, "chats.db");
        Sql(legacy, "create table legacy(id integer primary key)", true);
        g.Env["CHATS_DATA"] = other;
        Assert.NotEqual(0, g.Run("db", "migrate").ExitCode);
        Assert.Equal("legacy", Sql(legacy, "select group_concat(name) from sqlite_master"));
    }
}
