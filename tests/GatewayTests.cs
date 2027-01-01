public class GatewayTests
{
    [Fact]
    public async Task RoutingSwitchesPreserveConfiguration()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var c = g.Add("channels", ("name", "Fixture"), ("baseUrl", mock.Url), ("secret", Secret),
            ("timeout", 91), ("protocols", "chat,messages"));
        var m = g.Add("models", ("name", "Public"), ("description", "Persistent"), ("inputPrice", 42000));
        g.Add("bindings", ("modelId", m), ("channelId", c), ("upstream", "first"));
        var rev = g.Overview()["channels"]![0]!.Number("revision");
        var maintenance = Obj(("id", c), ("revision", rev), ("maintenance", true));
        g.Manage("channel-maintenance", maintenance);
        g.Manage("channel-status", maintenance.With(("enabled", false)), 400);
        Assert.Empty(g.Call("/api/catalog").AsArray());
        var channel = g.Overview()["channels"]![0]!;
        Assert.True(channel.Flag("enabled") && channel.Flag("maintenance") && channel.Flag("hasSecret"));
        Assert.Equal(91, channel.Number("timeout"));
        Assert.Contains("messages", channel.Text("protocols"));
        g.Manage("channel-maintenance", maintenance.With(("revision", rev + 1), ("maintenance", false)));
        g.Manage("model-status", Obj(("id", m), ("enabled", false)));
        Assert.Empty(g.Call("/api/catalog").AsArray());
        g.Manage("model-status", Obj(("id", m), ("enabled", true)));
        var item = Assert.Single(g.Call("/api/catalog").AsArray())!;
        Assert.Equal("Persistent", item.Text("description"));
        Assert.Equal(42000, item["prices"]![0]!.Number("input"));
        g.Raw("/api/route-load", status: 401);
        g.Call("/api/route-load", g.Admin);
    }

    [Fact]
    public async Task PublicCatalog()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        JsonArray Catalog() => g.Call("/api/catalog").AsArray();
        var user = g.Add("users", ("name", "Developer"));
        var key = g.Key(user);
        var model = Obj(("name", "Demo"), ("description", "**Fast**"), ("rates", Obj(("expenseInput", 42))));
        var id = g.Manage("models", model).Number("id");
        Assert.Empty(Catalog());
        foreach (var name in new[] { "internalA", "internalB", "internalC" })
        {
            var cid = g.Add("channels", ("name", name), ("baseUrl", mock.Url), ("secret", Secret),
                ("protocols", name == "internalB" ? "messages" : "chat"));
            var binding = Obj(("modelId", id), ("channelId", cid), ("upstream", name), ("priority", 10));
            if (name == "internalC") binding["rates"] = Obj(("fee", 125));
            g.Manage("bindings", binding);
        }
        var product = Assert.Single(Catalog())!;
        CheckRedaction(product.ToJsonString(), Secret, mock.Url, "internal", "expense", "priority", "grants");
        Assert.Equal("**Fast**", product.Text("description"));
        Assert.Equal(2, product.Items("prices").Count);
        Assert.Contains(product.Items("capabilities"), item => item!.ToString() == "messages");
        model = model.With(("id", id), ("grants", new JsonArray(1)));
        g.Manage("models", model);
        Assert.Empty(Catalog());
        g.Manage("models", model.With(("listed", true)));
        Assert.Single(Catalog());
        Assert.Empty(g.Call("/v1/models", key).Items("data"));
        g.Manage("models", model.With(("listed", false), ("grants", new JsonArray())));
        Assert.Empty(Catalog());
        Assert.Single(g.Call("/v1/models", key).Items("data"));
        g.Manage("models", model.With(("listed", true), ("enabled", false)));
        Assert.Empty(Catalog());
    }

    [Fact]
    public async Task PricingReservationsAndFairAdmission()
    {
        using var g = new Gateway();
        await using var mock = new Upstream { Protocols = true };
        await mock.Start();
        await g.Start();
        var user = g.Add("users", ("name", "Eve"), ("password", "example-only-123"));
        var other = g.Add("users", ("name", "Other"), ("unlimited", true));
        var key = g.Key(user);
        var denied = g.Key(other);
        g.AsOwner(user, "keys", Obj(("userId", user), ("name", "Old"), ("expires", 1)), 400);
        void Credit(int amount) => g.Manage("credit", Obj(("userId", user), ("amount", amount)));
        Credit(100);
        var prices = Obj(("name", "Pro"), ("inputPrice", 1000000), ("outputPrice", 2000000));
        var rates = Obj(("read", 20000), ("write", 3000000), ("hold", 50), ("expenseInput", 1000000));
        var model = g.Manage("models", prices.With(("rates", rates), ("grants", new JsonArray(user)))).Number("id");
        foreach (var up in new[] { "busy", "real" })
        {
            var cid = g.Add("channels", ("name", up), ("protocols", "chat,messages,responses"), ("baseUrl", mock.Url), ("secret", Secret), ("retry", true));
            g.Manage("bindings", Obj(("modelId", model), ("channelId", cid), ("upstream", up), ("priority", up == "busy" ? 100 : 99)));
        }
        const string path = "/v1/responses";
        var req = Obj(("model", "Pro"), ("input", "hello"), ("vendor", Obj(("custom", true))));
        var stream = req.With(("stream", true));
        g.Raw(path, denied, req, 404);
        Assert.Empty(g.Call("/v1/models", denied).Items("data"));
        using (var reply = g.Open(path, key, stream))
        {
            Assert.Contains("response.completed", Encoding.UTF8.GetString(Gateway.Read(reply)));
            Assert.True(reply.Headers.Contains("X-Request-Id"));
        }
        Assert.True(mock.Last.Body["vendor"]!.Flag("custom"));
        long Cost() => g.Overview()["logs"]![0]!.Number("cost");
        Assert.Equal(12, Cost());
        g.Raw("/v1/messages", key, stream);
        Assert.Equal(Secret, mock.Last.ApiKey);
        Assert.Empty(mock.Last.Auth);
        Assert.Equal(18, Cost());
        g.Raw("/v1/messages/count_tokens", key, req);
        Assert.Equal(0, Cost());
        async Task WhileReserved(Action test)
        {
            mock.Paused = Upstream.Signal();
            mock.Resume = Upstream.Signal();
            var first = g.Fetch(path, key, req.With(("pause", true)));
            try
            {
                await mock.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                test();
            }
            finally { mock.Resume.TrySetResult(); await first; }
        }
        await WhileReserved(() => g.Raw(path, key, req, 402));
        g.Raw(path, key, req.With(("missing", true)));
        g.Raw(path, key, req, 402);
        var item = Assert.Single(g.Command("billing", "pending").AsArray())!;
        Assert.Equal(50, item.Number("reserved"));
        Assert.Equal("pending", item.Text("state"));
        g.Cli("billing", "settle", item.Text("request"), "7");
        Assert.NotEqual(0, g.Run("billing", "settle", item.Text("request"), "7").ExitCode);
        Assert.Empty(g.Command("billing", "pending").AsArray());
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
        Assert.Equal(51, g.Overview()["users"]![1]!.Number("balance"));
        Assert.Equal(49L, Sql(g.Db, "select sum(cost) from daily"));
        Assert.Equal(5L, Sql(g.Db, "select sum(retries) from requests"));
        Credit(500);
        void Policy(string mode, int capacity) => g.Manage("policy", Obj(("scope", "model"), ("target", model), ("capacity", capacity), ("mode", mode), ("fair", mode != "off")));
        foreach (var mode in new[] { "shadow", "enforce" })
        {
            Policy(mode, 1);
            await WhileReserved(() =>
            {
                Assert.Single(g.Monitor().Items("active"));
                using var second = g.Open(path, key, req, mode == "enforce" ? 429 : 200);
                Gateway.Read(second);
                if (mode == "enforce") Assert.Equal("1", second.Headers.RetryAfter!.ToString());
                Assert.Equal(mode, g.Monitor()["decisions"]![0]!.Text("mode"));
            });
        }
        g.Raw(path, key, stream.With(("broken", true)));
        var id = Assert.Single(g.Monitor().Items("pending"))!.Text("request");
        string settle = "/api/settle/" + id;
        g.Raw(settle, g.Admin, Obj(), 400);
        g.Raw(settle, g.Admin, Obj(("amount", -1)), 400);
        g.Raw(settle, g.Admin, Obj(("amount", 0)), 204);
        g.Raw(settle, g.Admin, Obj(("amount", 1)), 400);
        Assert.Empty(g.Monitor().Items("pending"));
        Assert.Equal("settle:" + id, g.Monitor()["audit"]![0]!.Text("action"));
        Policy("enforce", 2);
        g.Manage("models", prices.With(("id", model), ("grants", new JsonArray(user, other))));
        await WhileReserved(() =>
        {
            g.Raw(path, denied, req);
            g.Raw(path, key, req, 429);
            Assert.Equal(1, g.Monitor()["decisions"]![0]!.Number("capacity"));
        });
        Policy("off", 2);
        Credit(10000);
        await Parallel.ForEachAsync(Enumerable.Range(0, 48), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },
            async (_, _) => Assert.Contains("response.completed", Encoding.UTF8.GetString(await g.Fetch(path, key, stream))));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
        Assert.Empty(g.Monitor().Items("active"));
    }
}
