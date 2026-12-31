public class GatewayTests
{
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
