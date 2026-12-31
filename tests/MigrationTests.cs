using System.Diagnostics;

public class MigrationTests
{
    [Fact]
    public void PairedToolAndCorruptFile()
    {
        using var g = new Gateway();
        g.Env["CHATS_MIGRATE_PATH"] = Gateway.Tool;
        Assert.Equal(g.Cli("--version"), g.Cli("migrate", "--offline", "--version"));
        var broken = Path.Combine(g.Root, "broken" + Gateway.Extension);
        File.WriteAllText(broken, "not the matching tool");
        g.Env["CHATS_MIGRATE_PATH"] = broken;
        var result = g.Run("migrate", "--offline", "--version");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("SHA256", result.Stderr);
        Assert.Contains("--analyze", g.Cli("migrate", "--help"));
    }

    [Fact] public Task SQLite() => Import(false);
    [Fact(Explicit = true)] public Task PostgreSQL() => Import(true);

    static async Task Import(bool postgres)
    {
        using var g = new Gateway();
        g.Env["CHATS_MIGRATE_PATH"] = Gateway.Tool;
        var source = Path.Combine(g.Root, "source backup.db");
        var plan = Path.Combine(g.Root, "plan.json");
        var draft = Path.Combine(g.Root, "draft.json");
        string container = "chats-test-" + Guid.NewGuid().ToString("N");
        string password = Guid.NewGuid().ToString("N");
        string key = Guid.NewGuid().ToString("N");
        // Fixed, independently generated bcrypt and Argon2id vectors for the synthetic "fixture-password".
        const string old = "$2a$10$9vpvojGoNcuFJka8IDRUe.OWv/iCMkt7X6dMA9dG2qW6ABph943aW";
        const string modern = "$argon2id$v=19$m=19456,t=2,p=1$Zml4dHVyZS0xMjM0NTY3OA$P+m48oXEG60cVnAlR4CafOvx4XbgPSuwTqrlrhpw7+M";
        var fixture = $$"""
            CREATE TABLE users(id int,username text,password text,role int,status int,quota bigint,email text,"group" text,deleted_at timestamp);
            INSERT INTO users VALUES (8,'Owner','{{old}}',100,1,50,NULL,'default',NULL),(4,'Reader','{{modern}}',1,1,70,NULL,'default',NULL);
            CREATE TABLE tokens(id int,user_id int,name text,key text,status int,expired_time bigint,unlimited_quota boolean,remain_quota bigint,model_limits_enabled boolean,model_limits text,allow_ips text,"group" text,deleted_at timestamp);
            INSERT INTO tokens VALUES (9,4,'example','{{key}}',1,-1,false,60,true,'Alpha','','',NULL);
            CREATE TABLE channels(id int,name text,base_url text,key text,status int,model_mapping text,header_override text,param_override text,channel_info jsonb);
            INSERT INTO channels VALUES(1,'First','http://127.0.0.1:1','mock-local',1,'{"Alpha":"real"}','','','{}'),(2,'Second','http://127.0.0.1:1','mock-local',1,'','','','{}');
            CREATE TABLE abilities(channel_id int,model text,priority int,weight int,"group" text,enabled boolean);
            INSERT INTO abilities VALUES(1,'Alpha',1,3,'default',true),(2,'Beta',2,1,'default',true);
            CREATE TABLE options(key text,value text);
            INSERT INTO options VALUES ('SystemName','Demo'),('ServerAddress','https://example.org'),('HomePageContent','<h1>Lab<br>Access</h1><p>Try it</p><script>bad()</script><h3>Help</h3><a href="https://example.org/docs">Docs</a>');
            CREATE TABLE two_fas(is_enabled boolean,deleted_at timestamp);
            CREATE TABLE user_subscriptions(status text);
            """;
        Output Docker(string? sql, params string[] args)
        {
            var start = new ProcessStartInfo("docker") { RedirectStandardInput = sql != null };
            start.Environment["POSTGRES_PASSWORD"] = password;
            foreach (var a in args) start.ArgumentList.Add(a);
            using var child = new Child(start);
            if (sql != null) child.Input(sql);
            return child.Finish(120);
        }
        void Execute(string sql)
        {
            if (!postgres) Sql(source, sql, true);
            else Assert.Equal(0, Docker(sql, "exec", "-i", container, "psql", "-v", "ON_ERROR_STOP=1", "-U", "postgres").ExitCode);
        }
        void Redacted(string output)
        {
            CheckRedaction(output, password, key, old, modern, "mock-local");
        }
        JsonNode Check(bool ok, params string[] args)
        {
            string[] location = postgres ? [] : ["--sqlite", source];
            var result = g.Run(["migrate", "--offline", "new-api", .. location, .. args]);
            Redacted(result.Stdout + result.Stderr);
            Assert.Equal(ok ? 0 : 1, result.ExitCode);
            return result.Stdout.Length == 0 ? Obj() : JsonNode.Parse(result.Stdout)!;
        }
        void Run(string action, bool ok = true)
        {
            var result = Check(ok, "--" + action, g.Data, plan);
            if (!ok) return;
            Assert.Equal(240, result.Number("totalMicroUnits"));
            Assert.Equal(1, result.Number("keys"));
            Assert.Single(result.Items("suggestions"));
        }
        try
        {
            if (postgres)
            {
                Assert.Equal(0, Docker(null, "run", "--rm", "-d", "--name", container, "-e", "POSTGRES_PASSWORD", "-p", "127.0.0.1::5432", "postgres:16").ExitCode);
                await Until(() => Docker(null, "exec", container, "pg_isready", "-h", "127.0.0.1", "-U", "postgres").ExitCode == 0, 60);
                int port = int.Parse(Docker(null, "port", container, "5432/tcp").Stdout.Split(':')[^1]);
                g.Env["CHATS_NEW_API_PG"] = $"Host=127.0.0.1;Port={port};Username=postgres;Password={password};Database=postgres";
            }
            Execute(fixture);
            var price = Obj(("input", 1), ("output", 4), ("read", 1), ("write", 1));
            var config = Obj(("quotaPerUnit", 500000), ("currency", "¤"), ("prices", Obj(("Alpha", price), ("Beta", price))),
                ("channels", JsonNode.Parse("""{"1":{"protocols":["chat"]},"2":{"protocols":["messages"]}}""")));
            File.WriteAllText(plan, config.ToJsonString());
            Assert.Equal("Demo", Check(true, "--site").Text("brand"));
            var counts = Check(true, "--analyze")["counts"]!;
            Assert.Equal(2, counts.Number("users"));
            Assert.Equal(2, counts.Number("models"));
            Check(true, "--generate-plan", draft);
            Check(false, "--generate-plan", draft);
            var text = File.ReadAllText(draft);
            Redacted(text);
            var template = JsonNode.Parse(text)!;
            Assert.Equal(-1, template["prices"]!["Alpha"]!.Number("read"));
            Assert.True(template["channels"]!["1"]!.Flag("maintenance"));
            Check(false, "--apply", g.Data, draft);
            Assert.False(Directory.Exists(g.Data));
            Execute("INSERT INTO two_fas VALUES(true,NULL);");
            Assert.NotEmpty(Check(false, "--analyze").Items("blockers"));
            Run("dry-run", false);
            Execute("DELETE FROM two_fas; UPDATE tokens SET allow_ips='127.0.0.1';");
            Assert.NotEmpty(Check(false, "--analyze").Items("blockers"));
            Run("dry-run", false);
            File.WriteAllText(plan, config.With(("quarantineRestrictedKeys", true)).ToJsonString());
            Run("apply");
            Run("verify");
            var site = JsonNode.Parse((string)Sql(g.Db, "select value from preferences where name='site'")!)!;
            Assert.Equal("Demo", site.Text("brand"));
            Assert.Equal("Lab", site.Text("title"));
            Assert.Equal("Access", site.Text("subtitle"));
            Assert.Equal("Try it", site.Text("description"));
            Assert.Equal("https://example.org", site.Text("baseUrl"));
            Assert.DoesNotContain("bad()", site.Text("content"));
            Assert.Contains("https://example.org/docs", site.Text("content"));
            Assert.Equal(0L, Sql(g.Db, "select enabled from api_keys"));
            Directory.Move(g.Data, Path.Combine(g.Root, "quarantined"));
            File.WriteAllText(plan, config.ToJsonString());
            Execute("UPDATE tokens SET allow_ips='';");
            Run("dry-run");
            Assert.False(Directory.Exists(g.Data));
            Run("apply");
            Run("apply", false);
            Run("verify");
            await g.Start();
            foreach (var name in new[] { "Owner", "Reader" })
            {
                var session = new Session(g);
                session.Login(name, "fixture-password");
                var overview = session.Call("overview");
                Assert.Equal("¤", overview.Text("currency"));
                Assert.Equal(name == "Owner" ? 100 : 140, overview["me"]!.Number("balance"));
            }
            Assert.Equal("Alpha", Assert.Single(g.Call("/v1/models", "sk-" + key).Items("data"))!.Text("id"));
            g.Raw("/v1/messages", "sk-" + key, Obj(("model", "Beta")), 404);
            Assert.Equal("Alpha", g.Call("/v1/models", key)["data"]![0]!.Text("id"));
            g.Stop();
            Assert.Equal(0L, Sql(g.Db, "select count(*) from users where password like '$%'"));
            Assert.Equal(120L, Sql(g.Db, "select budget from api_keys"));
            Assert.Equal(240L, Sql(g.Db, "select sum(delta) from ledger"));
            Run("verify", false);
            Execute("DROP TABLE tokens;");
            Assert.Contains(Check(false, "--analyze").Items("blockers"), n => n!.ToString() == "Missing table tokens");
        }
        finally
        {
            if (postgres) Docker(null, "stop", container);
        }
    }
}
