using System.Net;
using System.Net.Sockets;

public class StartupTests
{
    [Fact]
    public async Task UpgradePreservesChannelAvailability()
    {
        using var g = new Gateway();
        await g.Start();
        g.Add("users", ("name", "Operator"), ("role", 10));
        g.Add("users", ("name", "Reader"));
        foreach (var name in new[] { "online", "paused", "disabled", "both" })
            g.Add("channels", ("name", name), ("baseUrl", g.Url), ("enabled", name is "online" or "paused"));
        g.Stop();
        Sql(g.Db, """
            ALTER TABLE users ADD COLUMN admin INTEGER NOT NULL DEFAULT 0;
            UPDATE users SET admin=(role>=10);
            ALTER TABLE users DROP COLUMN role;
            ALTER TABLE channels ADD COLUMN maintenance INTEGER NOT NULL DEFAULT 0;
            UPDATE channels SET maintenance=1 WHERE name IN ('paused','both');
            ALTER TABLE probes DROP COLUMN diagnostic;
            DROP TRIGGER reset_capabilities;
            CREATE TRIGGER reset_capabilities AFTER UPDATE OF base_url,secret ON channels BEGIN
              DELETE FROM capabilities WHERE channel=NEW.id;
            END;
            ALTER TABLE capabilities ADD COLUMN applied INTEGER;
            ALTER TABLE capabilities DROP COLUMN diagnostic;
            DELETE FROM schema_migrations WHERE version>=4;
            """);
        g.Cli("db", "migrate");
        Assert.Equal(0L, Sql(g.Db, "SELECT count(*) FROM pragma_table_info('channels') WHERE name='maintenance'"));
        Assert.Equal("100,10,1", Sql(g.Db, "SELECT group_concat(role ORDER BY id) FROM users"));
        Assert.Equal(4L, Sql(g.Db, "SELECT count(*) FROM channels"));
        Assert.Equal("online", Sql(g.Db, "SELECT group_concat(name) FROM channels WHERE enabled"));
        await g.Start();
        Assert.All(g.Overview().Items("channels"), c => Assert.Null(c!["maintenance"]));
    }

    [Fact]
    public async Task SettingsPrecedenceAndOutput()
    {
        using var g = new Gateway();
        async Task Check(bool json, params string[] args)
        {
            await g.Start(args);
            var lines = g.Server.Lines.ToArray();
            var text = string.Join('\n', lines);
            Assert.False(text.Contains(g.Admin) || text.Contains('\x1b'));
            Assert.Contains(g.Url, text);
            Assert.Contains("chats.db", text);
            Assert.Contains("gateway.db", text);
            if (json)
            {
                var records = lines.Select(l => JsonNode.Parse(l)!).ToArray();
                Assert.Contains(records, x => x["State"]?["Addresses"]?.ToString() == g.Url);
            }
            else
            {
                Assert.Contains("AI Gateway & Playground", text);
                Assert.Contains("NativeAOT", text);
            }
            g.Stop();
        }
        await Check(false);
        Assert.False(File.Exists(Path.Combine(g.Data, "playground.db")));
        File.WriteAllText(Path.Combine(g.Root, "chats.json"), """{"logFormat":"json"}""");
        await Check(true);
        g.Env["CHATS_LOG_FORMAT"] = "text";
        await Check(false);
        await Check(true, "serve", "--log-format", "json");
        g.Env["CHATS_LOG_FORMAT"] = "json";
        await Check(true);
        await Check(false, "--log-format=text");
        Assert.Equal(2, g.Run("--log-format", "invalid").ExitCode);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    public void AddressConflict(string format)
    {
        using var g = new Gateway();
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        string url = "http://" + occupied.LocalEndpoint;
        var result = g.Run("serve", "--log-format", format, "--urls", url);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stdout);
        string message = Assert.Single(result.Stderr.Split('\n'));
        if (format == "json")
        {
            var error = JsonNode.Parse(message)!["error"]!;
            Assert.Equal("address_in_use", error.Text("type"));
            message = error.Text("message");
        }
        Assert.Contains(url, message);
        Assert.Contains("already in use", message);
        Assert.Contains("chats serve --urls", message);
        Assert.DoesNotContain("Exception", message);
        Assert.DoesNotContain("Hosting failed", message);
    }

    [Fact]
    public async Task LegacyLayoutWithUncheckpointedWal()
    {
        using var g = new Gateway();
        await g.Start();
        g.Stop();
        var old = Path.Combine(g.Data, "playground.db");
        var chats = Path.Combine(g.Data, "chats.db");
        foreach (var path in new[] { g.Db, chats }) Sql(path, "pragma journal_mode=delete");
        File.Move(chats, old);
        File.Move(g.Db, chats);
        // Capture the committed files before closing the last writer checkpoints the WAL.
        byte[] main, wal;
        static byte[] Capture(string path)
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            return bytes;
        }
        using (var db = OpenDb(old))
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "pragma journal_mode=wal; insert into conversations values('a',1,'retained',1,NULL,'{}')";
            cmd.ExecuteNonQuery();
            main = Capture(old);
            wal = Capture(old + "-wal");
            Assert.NotEmpty(wal);
        }
        File.WriteAllBytes(old, main);
        File.WriteAllBytes(old + "-wal", wal);
        g.Cli("db", "migrate");
        g.Cli("db", "migrate");
        Assert.True(File.Exists(g.Db));
        Assert.False(File.Exists(old));
        Assert.Equal("retained", Sql(chats, "select title from conversations where id='a'"));
        Sql(chats, "pragma journal_mode=delete");
        File.Copy(chats, old);
        Assert.NotEqual(0, g.Run("db", "migrate").ExitCode);
        Assert.Equal(File.ReadAllBytes(old), File.ReadAllBytes(chats));
        File.Delete(old);
        Sql(g.Db, "insert into schema_migrations values(8,0,'obsolete')");
        Assert.NotEqual(0, g.Run("db", "migrate").ExitCode);
        Assert.Equal("obsolete", Sql(g.Db, "select checksum from schema_migrations where version=8"));
    }

    [Fact]
    public async Task StaleReservation()
    {
        using var g = new Gateway();
        await g.Start();
        g.Add("users", ("name", "Existing"));
        g.Stop();
        Assert.Equal(7L, Sql(g.Db, "select count(*) from schema_migrations"));
        Sql(g.Db, "INSERT INTO requests(request,user_id,created,protocol,state,reserved,pricing,model,channel) VALUES('lost',2,0,'chat','active',50,'{}','model','channel')");
        g.Cli("db", "migrate");
        Assert.Equal("lost", g.Command("billing", "pending")[0]!.Text("request"));
        g.Cli("billing", "settle", "lost", "8");
        Assert.True(g.Command("doctor").Flag("healthy"));
        await g.Start();
        var state = g.Overview();
        Assert.Equal(-8, state["users"]![1]!.Number("balance"));
        Assert.Equal(599, state["logs"]![0]!.Number("status"));
        Assert.Single(state.Items("ledger"));
    }

    [Fact]
    public async Task MaintenanceAndSnapshotRotation()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        mock.Handler = (ctx, _) =>
        {
            ctx.Response.StatusCode = ctx.Request.Path == "/ready" && !ctx.Request.Headers.ContainsKey("Authorization") ? 200 : 400;
            return Task.CompletedTask;
        };
        await mock.Start();
        await g.Start();
        g.Add("channels", ("name", "Health"), ("baseUrl", mock.Url), ("secret", "fake-secret"), ("healthPath", "/ready"));
        g.Stop();
        Sql(g.Db, "insert into decisions values(1,0,'old',1,'global',0,'shadow',1,1)");
        File.WriteAllText(Path.Combine(g.Root, "chats.json"), """{"backupIntervalMinutes":1,"backupKeep":1,"healthIntervalSeconds":5,"diagnosticRetentionDays":1}""");
        string? previous = null;
        var folder = Path.Combine(g.Data, "snapshots");
        for (int i = 0; i < 2; i++)
        {
            await g.Start();
            await Until(() =>
            {
                if (!Directory.Exists(folder)) return false;
                var dirs = Directory.GetDirectories(folder, "chats-*").Where(s => !s.EndsWith(".tmp")).ToArray();
                var report = g.Monitor();
                if (dirs.Length != 1 || dirs[0] == previous || report.Items("probes").Count == 0 || report.Items("decisions").Count > 0) return false;
                Assert.Equal(200, report["probes"]![0]!.Number("status"));
                previous = dirs[0];
                return true;
            });
            Assert.Equal(new[] { "chats.db", "gateway.db" }, Directory.GetFiles(previous!, "*.db").Select(Path.GetFileName).Order());
            g.Stop();
        }
    }
}
