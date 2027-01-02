using System.Net.WebSockets;

public class EngineTests
{
    const string Chat = "/v1/chat/completions";
    static JsonObject Body(bool pause = false) => Obj(("model", "Demo"), ("messages", new JsonArray()), ("stream", pause), ("mode", pause ? "pause" : "normal"));
    static string Seed(Gateway g, Upstream mock)
    {
        var channel = g.Add("channels", ("name", "mock"), ("baseUrl", mock.Url));
        var model = g.Add("models", ("name", "Demo"), ("inputPrice", 1000000), ("outputPrice", 2000000));
        g.Manage("bindings", Obj(("modelId", model), ("channelId", channel), ("upstream", "up")));
        var id = g.Add("users", ("name", "local"));
        g.Cli("users", "credit", "local", "50000");
        return g.Key(id);
    }

    [Fact]
    public async Task PoolActiveCapShadowAndRetention()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = Seed(g, mock);
        // Legacy configuration omits the new queue limit.
        var rule = Obj(("name", "shared"), ("models", new JsonArray()), ("channels", new JsonArray()),
            ("target", 5), ("limit", 6), ("perUser", 1), ("maxQueue", 0), ("mode", "shadow"));
        g.Raw("/api/pools", g.Admin, rule, 204);
        Assert.Equal(0, g.Monitor()["pools"]![0]!.Number("maxQueuedPerUser"));
        using var hold = g.Open(Chat, key, Body(true));
        g.Raw(Chat, key, Body());
        g.Raw("/api/pools", g.Admin, rule.With(("mode", "enforce")), 204);
        g.Raw(Chat, key, Body(), 429);
        mock.Resume.TrySetResult();
        Gateway.Read(hold);
        Assert.Equal(0, g.Command("status").Number("inferenceSql"));
        const string url = "/api/concurrency/history?pool=shared&minutes=60&mode=";
        Assert.Equal(1, g.Call(url + "shadow", g.Admin)["total"]!["counts"]!.Number("shadow"));
        Assert.Equal(1, g.Call(url + "enforce", g.Admin)["total"]!["counts"]!.Number("poolFull"));
        g.Raw(url + "invalid", g.Admin, status: 400);
        string logs = Path.Combine(g.Data, "logs.db");
        g.Stop();
        Sql(logs, """
            INSERT INTO pool_minutes VALUES
            (unixepoch()-31*86400,'old','shadow','{}','{}'),
            (unixepoch()-29*86400,'old','shadow','{}','{}');
            """);
        await g.Start();
        await Until(() => (long)Sql(logs, "SELECT count(*) FROM pool_minutes WHERE pool='old'")! == 1);
        var history = g.Call("/api/concurrency/history?pool=old&minutes=43200&mode=shadow", g.Admin);
        Assert.Single(history.Items("points"));
    }

    [Theory]
    [InlineData("async")]
    [InlineData("balanced")]
    [InlineData("durable")]
    public async Task NoForegroundSqlAndReconcile(string mode)
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        g.Env["CHATS_BILLING__MODE"] = mode;
        await g.Start();
        string key = Seed(g, mock);
        Assert.NotEqual(0, g.Run("serve").ExitCode);
        g.Cli("channels", "disable", "1");
        g.Raw(Chat, key, Body(), 404);
        g.Cli("channels", "enable", "1");
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => g.Fetch(Chat, key, Body())));
        g.Cli("billing", "flush");
        var perf = g.Command("status");
        Assert.Equal(mode, perf.Text("mode"));
        Assert.Equal(0, perf.Number("inferenceSql"));
        Assert.Equal(32, perf["stages"]!["settlement"]!.Number("count"));
        Assert.Equal(50000 - 32 * 20, g.Command("users", "balance", "local")[0]!.Number("balance"));
        Assert.Equal(32, g.Command("sql", "SELECT count(*) AS n FROM usage_logs")[0]!.Number("n"));
        Assert.NotEqual(0, g.Run("sql", "DELETE FROM users").ExitCode);
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
        g.Raw("/api/performance", key, null, 401);
        Sql(g.Db, "UPDATE usage_logs SET created=0");
        Assert.Equal(32, g.Command("prune").Number("usage"));
        Assert.Equal(32, g.Command("prune", "--apply").Number("usage"));
        Assert.Equal(0L, Sql(g.Db, "SELECT count(*) FROM usage_logs"));
        Assert.Equal(640L, Sql(g.Db, "SELECT sum(cost) FROM daily"));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
    }

    [Fact]
    public async Task WriterRecoversAfterBlockedCommit()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = Seed(g, mock);
        Sql(g.Db, "CREATE TRIGGER block BEFORE INSERT ON usage_logs BEGIN SELECT RAISE(ABORT,'test failure'); END");
        var flight = g.Fetch(Chat, key, Body());
        await Until(() => !g.Call("/api/performance", g.Admin).Flag("healthy"));
        g.Raw(Chat, key, Body(), 503);
        Sql(g.Db, "DROP TRIGGER block");
        await flight;
        g.Cli("billing", "flush");
        Assert.Equal(49980L, Sql(g.Db, "SELECT balance FROM users WHERE name='local'"));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
    }

    [Fact]
    public async Task CrashLeavesDurableHoldForOneManualResolution()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        g.Env["CHATS_BILLING__MODE"] = "durable";
        await g.Start();
        var key = Seed(g, mock);
        using var old = g.Open(Chat, key, Body(true));
        var request = (string)Sql(g.Db, "SELECT request FROM requests WHERE state='active'")!;
        g.Stop();
        mock.Resume.TrySetResult();
        await g.Start();
        Assert.Equal("pending", Sql(g.Db, "SELECT state FROM requests"));
        g.Cli("billing", "settle", request, "10");
        Assert.NotEqual(0, g.Run("billing", "settle", request, "10").ExitCode);
        Assert.Equal(49990L, Sql(g.Db, "SELECT balance FROM users WHERE name='local'"));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
    }

    [Fact]
    public async Task FailedReplacementAndWebSocketRestart()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = Seed(g, mock);
        Assert.NotEqual(0, g.Run("serve", "--take-over", "--port", FreePort().ToString()).ExitCode);
        Assert.True(g.Command("status", "--json", "--data", g.Data).Flag("healthy"));
        using var ws = new ClientWebSocket();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        ws.Options.SetRequestHeader("Authorization", "Bearer " + key);
        await ws.ConnectAsync(new Uri(g.Url.Replace("http:", "ws:") + "/v1/responses"), limit.Token);
        using var next = g.Launch("serve", "--take-over");
        var result = await ws.ReceiveAsync(new ArraySegment<byte>(new byte[256]), limit.Token);
        Assert.Equal((WebSocketCloseStatus)1012, result.CloseStatus);
        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", limit.Token);
        await Until(() => g.Server.Exited);
        Assert.Equal(Upstream.Ok, await g.Fetch(Chat, key, Body()));
    }

    [Fact]
    public async Task RecoverCompletionAfterSuccessorCrash()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = Seed(g, mock);
        using var old = g.Open(Chat, key, Body(true));
        using (var next = g.Launch("serve", "--take-over"))
        {
            await Until(() => next.Exited || next.Lines.Any(x => x.Contains("Now listening")));
            Assert.False(next.Exited);
            await Until(() => (long)Sql(g.Db, "SELECT count(*) FROM handoff")! == 1);
            await Task.Delay(150, TestContext.Current.CancellationToken);
        }
        mock.Resume.TrySetResult();
        await Until(() => (long)Sql(g.Db, "SELECT count(*) FROM handoff WHERE completion IS NOT NULL")! == 1);
        using var recovered = g.Launch("serve");
        await Until(() => recovered.Exited || recovered.Lines.Any(x => x.Contains("Now listening")));
        Assert.False(recovered.Exited);
        Assert.Equal(Upstream.Stream, Gateway.Read(old));
        await Until(() => g.Server.Exited);
        Assert.Equal(0L, Sql(g.Db, "SELECT count(*) FROM handoff"));
        Assert.Equal(49990L, Sql(g.Db, "SELECT balance FROM users WHERE name='local'"));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
    }

    [Fact]
    public async Task TransferStreamingCharge()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var key = Seed(g, mock);
        using var old = g.Open(Chat, key, Body(true));
        using var next = g.Launch("serve", "--take-over");
        await Until(() => next.Exited || next.Lines.Any(x => x.Contains("Now listening")));
        Assert.False(next.Exited);
        Assert.Equal(1L, Sql(g.Db, "SELECT count(*) FROM handoff"));
        Assert.Equal(Upstream.Ok, await g.Fetch(Chat, key, Body()));
        mock.Resume.TrySetResult();
        Assert.Equal(Upstream.Stream, Gateway.Read(old));
        await Until(() => g.Server.Exited);
        Assert.Equal(0L, Sql(g.Db, "SELECT count(*) FROM handoff"));
        Assert.Equal(49970L, Sql(g.Db, "SELECT balance FROM users WHERE name='local'"));
        Assert.Equal(2L, Sql(g.Db, "SELECT count(*) FROM requests WHERE state='settled'"));
        Assert.True(g.Command("billing", "reconcile").Flag("healthy"));
    }
}
