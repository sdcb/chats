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
        Assert.Contains("--non-interactive", g.Cli("migrate", "--help"));
        var legacy = g.Run("migrate", "--analyze");
        Assert.Equal(2, legacy.ExitCode);
        Assert.Contains("chats migrate", legacy.Stderr);
    }

    [Fact] public Task SQLite() => Import(false);
    [Fact(Explicit = true)] public Task PostgreSQL() => Import(true);

    static async Task Import(bool postgres)
    {
        using var g = new Gateway();
        g.Env["CHATS_MIGRATE_PATH"] = Gateway.Tool;
        var source = Path.Combine(g.Root, "source backup.db");

        string container = "chats-test-" + Guid.NewGuid().ToString("N");
        string password = Guid.NewGuid().ToString("N");
        string key = Guid.NewGuid().ToString("N");
        // Fixed, independently generated bcrypt and Argon2id vectors for the synthetic "fixture-password".
        const string old = "$2a$10$9vpvojGoNcuFJka8IDRUe.OWv/iCMkt7X6dMA9dG2qW6ABph943aW";
        const string modern = "$argon2id$v=19$m=19456,t=2,p=1$Zml4dHVyZS0xMjM0NTY3OA$P+m48oXEG60cVnAlR4CafOvx4XbgPSuwTqrlrhpw7+M";
        var recent = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60;
        var fixture = $$"""
            CREATE TABLE users(id int,username text,password text,role int,status int,quota bigint,email text,"group" text,deleted_at timestamp);
            INSERT INTO users VALUES (8,'Owner','{{old}}',100,1,50,NULL,'default',NULL),(4,'Reader','{{modern}}',1,1,70,NULL,'default',NULL),(9,'Operator','{{old}}',10,1,0,NULL,'default',NULL);
            CREATE TABLE tokens(id int,user_id int,name text,key text,status int,expired_time bigint,unlimited_quota boolean,remain_quota bigint,model_limits_enabled boolean,model_limits text,allow_ips text,"group" text,deleted_at timestamp);
            INSERT INTO tokens VALUES (9,4,'example','{{key}}',1,-1,false,60,true,'Alpha','','',NULL);
            CREATE TABLE channels(id int,name text,base_url text,key text,status int,model_mapping text,header_override text,param_override text,channel_info jsonb);
            INSERT INTO channels VALUES(1,'First','http://127.0.0.1:1','mock-local',1,'{"Alpha":"real"}','','','{}'),(2,'Second','http://127.0.0.1:1','mock-local',1,'','','','{}');
            CREATE TABLE abilities(channel_id int,model text,priority int,weight int,"group" text,enabled boolean);
            INSERT INTO abilities VALUES(1,'Alpha',1,3,'default',true),(2,'Beta',2,1,'default',true);
            CREATE TABLE options(key text,value text);
            INSERT INTO options VALUES ('general_setting.quota_display_type','{{(postgres ? "CNY" : "CUSTOM")}}'),
                ('general_setting.custom_currency_symbol','Pts'),('general_setting.custom_currency_exchange_rate','9');
            INSERT INTO options VALUES ('SystemName','Demo'),('ServerAddress','https://example.org'),('HomePageContent','<h1>Lab<br>Access</h1><p>Try it</p><script>bad()</script><h3>Help</h3><a href="https://example.org/docs">Docs</a>');
            ALTER TABLE channels ADD COLUMN type int DEFAULT 1;
            UPDATE channels SET type=14,base_url='http://127.0.0.1:1/v1' WHERE id=2;
            INSERT INTO options VALUES ('ModelRatio','{"Alpha":0.5}'),('CompletionRatio','{"Alpha":4}'),
                ('CacheRatio','{"Alpha":0.02}'),('CreateCacheRatio','{"Alpha":1.25}'),('ModelPrice','{"Beta":0.05}');
            CREATE TABLE two_fas(is_enabled boolean,deleted_at timestamp,user_id int);
            CREATE TABLE logs(id int,user_id int,created_at bigint,type int,model_name text,quota int,prompt_tokens int,completion_tokens int,use_time int,is_stream boolean,channel_id int,token_id int,request_id text,other text);
            INSERT INTO logs VALUES (10,4,{{recent}},2,'Alpha',17,80,40,3,true,1,9,'shared','{"cache_tokens":60,"cache_write_tokens":3,"request_path":"/v1/chat/completions","frt":200}'),
              (11,4,{{recent}},5,'Alpha',0,0,0,0,false,1,77,'shared','{}');
            CREATE TABLE top_ups(user_id int,complete_time int,credit_quota bigint,status text);
            INSERT INTO top_ups VALUES (4,4500,20,'success'),(4,4600,80,'pending');
            CREATE TABLE user_subscriptions(status text,user_id int);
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
        Output Check(bool ok, params string[] args)
        {
            var result = g.Run(["migrate", "--offline", .. args]);
            Redacted(result.Stdout + result.Stderr);
            Assert.Equal(ok ? 0 : 1, result.ExitCode);
            return result;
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
            string pg = postgres ? g.Env["CHATS_NEW_API_PG"] : "";
            g.Env.Remove("CHATS_NEW_API_PG");
            Assert.Contains("CHATS_NEW_API_PG", Check(false, "--non-interactive").Stderr);
            var answer = postgres ? "1\n" + pg : "2\n" + source;
            var cancelled = g.Interactive(answer + "\nn", "migrate");
            Redacted(cancelled.Stdout + cancelled.Stderr);
            Assert.Contains("Cancelled", cancelled.Stderr);
            Assert.False(Directory.Exists(g.Data));
            if (postgres) g.Env["CHATS_NEW_API_PG"] = pg;
            else g.Env["CHATS_NEW_API_SQLITE"] = source;
            if (!postgres)
            {
                g.Env["CHATS_NEW_API_PG"] = "Host=invalid.invalid";
                Assert.Contains("only one", Check(false, "--non-interactive").Stderr);
                g.Env.Remove("CHATS_NEW_API_PG");
                var alternate = Path.Combine(g.Root, "alternate");
                Check(true, "--non-interactive", "--sqlite", source, "--data", alternate);
                Assert.True(File.Exists(Path.Combine(alternate, "gateway.db")));
                var accepted = g.Interactive("OVERWRITE", "migrate", "--data", alternate);
                Assert.Equal(0, accepted.ExitCode);
                Assert.Single(Directory.GetDirectories(g.Root, "alternate.backup-*"));
            }
            Execute("INSERT INTO two_fas VALUES(true,NULL,8);");
            Assert.Contains("root", Check(false, "--non-interactive").Stderr);
            Execute("DELETE FROM two_fas; UPDATE tokens SET allow_ips='127.0.0.1';");
            var first = g.Interactive("y", "migrate", "new-api");
            Redacted(first.Stdout + first.Stderr);
            Assert.Equal(0, first.ExitCode);
            Assert.Contains("verified", first.Stdout);
            Assert.Contains("Restricted key", first.Stderr);
            Assert.Equal(1000000L, Sql(g.Db, "select input_price from models where name='Alpha'"));
            Assert.Equal(4000000L, Sql(g.Db, "select output_price from models where name='Alpha'"));
            Assert.Equal(20000L, Sql(g.Db, "select json_extract(rates,'$.read') from models where name='Alpha'"));
            Assert.Equal(1250000L, Sql(g.Db, "select json_extract(rates,'$.write') from models where name='Alpha'"));
            Assert.Equal(50000L, Sql(g.Db, "select json_extract(rates,'$.fee') from models where name='Beta'"));
            Assert.Equal("http://127.0.0.1:1/v1", Sql(g.Db, "select base_url from channels where id=2"));
            var site = JsonNode.Parse((string)Sql(g.Db, "select value from preferences where name='site'")!)!;
            Assert.Equal("Demo", site.Text("brand"));
            Assert.Equal("Lab", site.Text("title"));
            Assert.Equal("Access", site.Text("subtitle"));
            Assert.Equal("Try it", site.Text("description"));
            Assert.Equal("https://example.org", site.Text("baseUrl"));
            Assert.DoesNotContain("bad()", site.Text("content"));
            Assert.Contains("https://example.org/docs", site.Text("content"));
            Assert.Equal(0L, Sql(g.Db, "select enabled from api_keys"));
            Execute("UPDATE tokens SET allow_ips='';");
            var declined = g.Interactive("n", "migrate");
            Assert.Contains("Cancelled", declined.Stderr);
            g.Env["CHATS_MIGRATE_NON_INTERACTIVE"] = "1";
            Assert.Contains("--overwrite", Check(false).Stderr);
            Assert.Equal(0L, Sql(g.Db, "select enabled from api_keys"));
            g.Env["CHATS_MIGRATE_OVERWRITE"] = "1";
            var report = JsonNode.Parse(Check(true).Stdout)!;
            Assert.Equal(240, report.Number("totalMicroUnits"));
            Assert.Equal(2, report["history"]!.Number("requests"));
            Assert.Equal(1, report["history"]!.Number("retiredKeys"));
            Assert.Equal(60, report["history"]!.Number("cached"));
            Assert.Equal(3, report["history"]!.Number("written"));
            Assert.Equal(34, report["history"]!.Number("cost"));
            Assert.Equal(1, report["history"]!.Number("credits"));
            Assert.Equal(140L, Sql(g.Db, "SELECT balance FROM ledger WHERE user_id=2 ORDER BY id DESC LIMIT 1"));
            Assert.Equal(40L, Sql(g.Db, "SELECT delta FROM ledger WHERE reason='New API top-up'"));
            Assert.Equal(2L, Sql(g.Db, "select sum(calls) from activity"));
            Assert.Equal(postgres ? "¥" : "Pts", report.Text("currency"));
            Assert.Equal(1, report.Number("keys"));
            Assert.Equal(3, report.Number("accounts"));
            Assert.Equal(2, report.Number("models"));
            Assert.Equal(0L, Sql(Path.Combine(report.Text("backup"), "gateway.db"), "select enabled from api_keys"));
            Assert.Equal(1L, Sql(g.Db, "select enabled from api_keys"));
            var other = Directory.CreateDirectory(Path.Combine(g.Root, "other")).FullName;
            File.WriteAllText(Path.Combine(other, "untouched"), "ok");
            Assert.Contains("Unrecognized", Check(false, "--data", other).Stderr);
            Assert.Equal("ok", File.ReadAllText(Path.Combine(other, "untouched")));
            await g.Start();
            Assert.Contains("busy", Check(false).Stderr.Split('\n').Last());
            var operatorSession = new Session(g);
            operatorSession.Login("Operator", "fixture-password");
            Assert.Equal(10, operatorSession.Call("overview")["me"]!.Number("role"));
            foreach (var name in new[] { "Owner", "Reader" })
            {
                var session = new Session(g);
                session.Login(name, "fixture-password");
                var overview = session.Call("overview");
                Assert.Equal(name == "Owner" ? 100 : 1, overview["me"]!.Number("role"));
                Assert.Equal(postgres ? "¥" : "Pts", overview.Text("currency"));
                var logs = session.Call("workspace/logs").AsArray();
                if (name == "Owner")
                {
                    Assert.Empty(overview.Items("keys"));
                    Assert.Empty(logs);
                    var monitor = session.Call("monitor");
                    foreach (var dimension in new[] { "users", "models", "channels" })
                    {
                        var rank = Assert.Single(monitor.Items(dimension))!;
                        Assert.Equal(80, rank.Number("input"));
                        Assert.Equal(60, rank.Number("cached"));
                        Assert.Equal(34, rank.Number("revenue"));
                    }
                    Assert.Equal(2, session.Call("workspace/logs?scope=all").AsArray().Count);
                    session.Call("manage/copy-key", Obj(("id", 9)), 403);
                }
                else
                {
                    Assert.Equal(2, logs.Count);
                    Assert.Equal("sk-" + key, session.Call("manage/copy-key", Obj(("id", 9))).Text("key"));
                    Assert.Null(logs[0]!["channel"]);
                    Assert.Equal(34, overview["keys"]![0]!.Number("spent"));
                    Assert.Equal(1, session.Call("workspace/stats?from=0&group=model")[0]!.Number("errors"));
                    Assert.Single(session.Call($"workspace/logs?before={recent}&id=2").AsArray());
                    session.Call("workspace/ledger?scope=all", status: 403);
                    session.Call("workspace/stats?group=user", status: 403);
                }
                Assert.Equal(name == "Owner" ? 100 : 140, overview["me"]!.Number("balance"));
            }
            Assert.Equal("Alpha", Assert.Single(g.Call("/v1/models", "sk-" + key).Items("data"))!.Text("id"));
            g.Raw("/v1/messages", "sk-" + key, Obj(("model", "Beta")), 404);
            Assert.Equal("Alpha", g.Call("/v1/models", key)["data"]![0]!.Text("id"));
            g.Stop();
            Assert.Equal(0L, Sql(g.Db, "select count(*) from users where password like '$%'"));
            Assert.Equal(120L, Sql(g.Db, "select budget from api_keys"));
            Assert.Equal(240L, Sql(g.Db, "select sum(delta) from ledger"));
            Execute("UPDATE channels SET type=58 WHERE id=1; DELETE FROM options WHERE key='ModelPrice';");
            var overwrite = JsonNode.Parse(Check(true, "new-api", "--overwrite").Stdout)!;
            Assert.Equal(1, overwrite.Number("channelsForReview"));
            Assert.Equal(1, overwrite.Number("disabledModels"));
            Assert.True(File.Exists(Path.Combine(overwrite.Text("backup"), "chats.db")));
            Assert.Equal(0L, Sql(g.Db, "select enabled from channels where id=1"));
            Assert.Equal(0L, Sql(g.Db, "select enabled from models where name='Beta'"));
            Execute("""INSERT INTO options VALUES ('billing_setting.billing_mode','{"Beta":"tiered_expr"}'), ('billing_setting.billing_expr','{"Beta":"tier(\"base\", p * 1 + c * 4 + cr * 0.02)"}');""");
            Check(true);
            Assert.Equal(20000L, Sql(g.Db, "SELECT json_extract(rates,'$.read') FROM models WHERE name='Beta'"));
            Execute("DROP TABLE tokens;");
            Assert.Contains("Missing table tokens", Check(false).Stderr);
            Assert.Equal(240L, Sql(g.Db, "select sum(delta) from ledger"));
        }
        finally
        {
            if (postgres) Docker(null, "stop", container);
        }
    }
}
