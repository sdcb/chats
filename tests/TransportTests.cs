using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.WebSockets;

public class TransportTests
{
    static async Task<JsonNode?> Receive(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16384];
        int used = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(used), token);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            used += result.Count;
            if (result.EndOfMessage) return JsonNode.Parse(buffer.AsSpan(0, used));
            if (used == buffer.Length) throw new InvalidDataException();
        }
    }
    static Task Send(WebSocket socket, string json, CancellationToken token) =>
        socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, token);

    [Fact]
    public async Task ContinuationQueueCompressionAndCircuit()
    {
        using var g = new Gateway();
        await using var ws = new Upstream();
        await using var http = new Upstream { Protocols = true };
        var seen = new ConcurrentQueue<JsonNode>();
        ws.Socket = async ctx =>
        {
            if (ctx.Request.Headers.Authorization != "Bearer " + Secret) { ctx.Response.StatusCode = 401; return; }
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            var token = ctx.RequestAborted;
            while (await Receive(socket, token) is JsonNode frame)
            {
                seen.Enqueue(frame);
                if (frame.Text("type") == "response.cancel")
                {
                    await Send(socket, """{"type":"response.cancelled","response":{"usage":{"input_tokens":2,"output_tokens":1}}}""", token);
                    continue;
                }
                if ((frame["response"] ?? frame).Text("model") != "actual") throw new InvalidDataException();
                await Send(socket, """{"type":"response.output_text.delta","delta":"OK"}""", token);
                if (frame["pause"] != null) continue;
                await Send(socket, """{"type":"response.completed","response":{"id":"r1","usage":{"input_tokens":10,"output_tokens":3}}}""", token);
            }
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
        };
        await ws.Start();
        await http.Start();
        await g.Start();
        var user = g.Add("users", ("name", "tester"), ("unlimited", true));
        var key = g.AsOwner(user, "keys", Obj(("name", "session"), ("userId", user), ("allowedModels", new JsonArray("Alpha")))).Text("key");
        var model = g.Add("models", ("name", "Alpha"), ("inputPrice", 1000000), ("outputPrice", 2000000));
        long Channel(Upstream server, string protocols)
        {
            var cid = g.Add("channels", ("name", protocols), ("baseUrl", server.Url), ("secret", Secret), ("protocols", protocols));
            g.Manage("bindings", Obj(("modelId", model), ("channelId", cid), ("upstream", "actual"), ("protocols", protocols)));
            return cid;
        }
        long first = Channel(ws, "ws"), second = Channel(http, "compact,responses");
        void Policy(int rpm, int size = 3, int wait = 2, int userQueue = 0) => g.Raw("/api/pools", g.Admin, Obj(("name", "shared"), ("models", new JsonArray()), ("channels", new JsonArray(first, second)),
            ("mode", "enforce"), ("target", 1), ("limit", 1), ("reserve", 0), ("perUser", 1), ("maxQueuedPerUser", userQueue), ("maxQueue", size), ("waitSeconds", wait), ("rpm", rpm)), 204);
        Policy(0);
        const string path = "/v1/responses", compact = path + "/compact";
        var body = Obj(("model", "Alpha"));
        using (var client = new ClientWebSocket())
        {
            client.Options.Proxy = null;
            client.Options.SetRequestHeader("Authorization", "Bearer " + key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            await client.ConnectAsync(new Uri(g.Url.Replace("http:", "ws:") + path), token);
            async Task<JsonNode> Next() => await Receive(client, token) ?? throw new EndOfStreamException();
            foreach (var frame in new[] { body.With(("input", "hello")), Obj(("response", body.With(("previous_response_id", "r1")))) })
            {
                await Send(client, frame.With(("type", "response.create")).ToJsonString(), token);
                Assert.Equal("OK", (await Next()).Text("delta"));
                Assert.Equal("response.completed", (await Next()).Text("type"));
                Assert.Empty(g.Monitor().Items("active"));
            }
            Assert.Equal("r1", seen.ElementAt(1)["response"]!.Text("previous_response_id"));
            Assert.Equal(new long[] { 16, 16 }, g.Overview().Items("logs").Select(x => x!.Number("cost")));
            async Task Pause()
            {
                await Send(client, """{"type":"response.create","model":"Alpha","pause":true}""", token);
                Assert.Equal("OK", (await Next()).Text("delta"));
            }
            async Task Cancel()
            {
                await Send(client, """{"type":"response.cancel"}""", token);
                Assert.Equal("response.cancelled", (await Next()).Text("type"));
            }
            await Pause();
            var queued = g.Fetch(compact, key, body);
            await Until(() => g.Monitor().Items("waiting").Count > 0, 2);
            await Cancel();
            Assert.Equal(3, JsonNode.Parse(await queued)!["usage"]!.Number("output_tokens"));
            Assert.Empty(g.Monitor().Items("active"));
            Assert.Empty(g.Monitor().Items("waiting"));
            Policy(0, 3, 1, 1);
            await Pause();
            string? Rejected()
            {
                using var rejection = g.Open(path, key, body, 429);
                return rejection.Headers.RetryAfter?.ToString();
            }
            var timeout = Task.Run(Rejected, token);
            await Until(() => g.Monitor().Items("waiting").Count > 0, 2);
            Assert.Equal("1", Rejected());
            Assert.False(timeout.IsCompleted);
            Assert.Equal("1", await timeout);
            Assert.Empty(g.Monitor().Items("waiting"));
            await Cancel();
            Policy(0);
        }
        var payload = Encoding.UTF8.GetBytes(body.With(("vendor", "retained")).ToJsonString());
        using var gzip = new MemoryStream();
        using (var compressor = new GZipStream(gzip, CompressionLevel.Fastest, true)) compressor.Write(payload);
        using var zstd = new ZstdSharp.Compressor();
        foreach (var (encoding, data) in new[] { ("gzip", gzip.ToArray()), ("zstd", zstd.Wrap(payload).ToArray()) })
        {
            using var post = g.Request(compact, key);
            post.Method = HttpMethod.Post;
            post.Content = new ByteArrayContent(data);
            post.Content.Headers.ContentType = new("application/json");
            post.Content.Headers.ContentEncoding.Add(encoding);
            using var result = g.Send(post);
            Gateway.Read(result);
            Assert.Equal("retained", http.Last.Body.Text("vendor"));
        }
        var results = g.Call("/api/probe", g.Admin, Obj(("channel", second), ("suite", "full"))).AsArray();
        Assert.Equal(4, results.Count);
        Assert.DoesNotContain(results, r => r!.Text("protocol").EndsWith("-web-search"));
        foreach (var result in results)
            if (result!.Text("protocol") == "responses-tool-search") Assert.Equal("unknown", result!.Text("detected"));
            else Assert.Equal(200, result!.Number("status"));
        Assert.Equal(200, g.Command("probe", "channel", first.ToString(), "--suite", "full")[0]!.Number("status"));
        Assert.Equal(5, g.Monitor().Items("probes").Count);
        Assert.True(g.Command("stats").Number("samples") >= 1);
        var request = g.Command("logs", "usage")[0]!.Text("request");
        var attempts = g.Call("/api/attempts/" + request, g.Admin);
        Assert.Equal(200, attempts[0]!.Number("status"));
        await Until(() => JsonNode.DeepEquals(attempts, g.Command("logs", request)), 5);
        Assert.Empty(g.Call("/api/overview?model=Unknown", g.Admin).Items("logs"));
        string backup = Path.Combine(g.Root, "backup");
        g.Cli("db", "snapshot", backup);
        Assert.Equal(new[] { "chats.db", "gateway.db" }, Directory.GetFiles(backup, "*.db", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        var limited = g.AsOwner(user, "keys", Obj(("userId", user), ("name", "quota"), ("budget", 61))).Text("key");
        g.Raw(path, limited, body);
        g.Raw(path, limited, body, 402);
        Policy(1);
        g.Raw(path, key, body);
        g.Raw(path, key, body, 429);
        Assert.Equal("rpm:shared", g.Monitor()["decisions"]![0]!.Text("scope"));
        Policy(0);
        void Route(bool enabled, string upstream)
        {
            g.Manage("channels", Obj(("id", second), ("name", "compact,responses"), ("baseUrl", http.Url), ("protocols", "compact,responses"), ("enabled", enabled)));
            g.Manage("bindings", Obj(("modelId", model), ("channelId", second), ("upstream", upstream)));
        }
        Route(false, "actual");
        g.Raw(path, key, body, 404);
        Route(true, "busy");
        int before = http.Seen.Count;
        for (int i = 0; i < 4; i++) g.Raw(path, key, body, 503);
        Assert.Equal(before + 3, http.Seen.Count);
        Assert.Equal("responses", g.Monitor()["circuits"]![0]!.Text("protocol"));
        Route(true, "actual");
        g.Raw(compact, key, body);
        const string history = "/api/concurrency/history?pool=shared&mode=enforce&minutes=60&users=1";
        var report = g.Call(history, g.Admin);
        var total = report["total"]!;
        Assert.Equal(1, total.Number("peak"));
        Assert.Equal(1, total.Number("waiting"));
        Assert.Equal(1, total["counts"]!.Number("userFull"));
        Assert.Equal(1, total["counts"]!.Number("timeout"));
        Assert.Equal(1, total["counts"]!.Number("waited"));
        Assert.True(total.Number("p95") >= 900);
        Assert.Single(report.Items("users"));
        Assert.Empty(g.Call(history.Replace("enforce","shadow"), g.Admin).Items("points"));
        Assert.Empty(g.Call("/api/monitor/policies", g.Admin).Items("users"));
        using var successor = OperatingSystem.IsLinux() || OperatingSystem.IsWindows() ? g.Launch("serve","--take-over") : null;
        if (successor != null) await Until(() => g.Server.Exited);
        Assert.True(JsonNode.DeepEquals(total, g.Call(history, g.Admin)["total"]));
        g.Manage("delete-pool", Obj(("name","shared")));
        Assert.Empty(g.Monitor().Items("pools"));
        g.Manage("policy", Obj(("scope","global"),("capacity",3),("mode","shadow")));
        g.Manage("delete-policy", Obj(("scope","global")));
        Assert.Empty(g.Monitor().Items("policies"));
    }
}
