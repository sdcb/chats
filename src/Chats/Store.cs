using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace Chats;

sealed class Store : IDisposable
{
    readonly SqliteConnection db;
    SqliteTransaction? transaction;
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    public static string NewKey() => "sk-chats-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public Store(string path)
    {
        db = new(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 5 }.ToString());
        db.Open();
        Run("PRAGMA busy_timeout=5000;");
    }

    public void Dispose() => db.Dispose();

    SqliteCommand Command(string sql, params object?[] values)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = transaction;
        for (int i = 0; i < values.Length; i++)
            cmd.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
        return cmd;
    }

    int Run(string sql, params object?[] values)
    {
        using var cmd = Command(sql, values);
        return cmd.ExecuteNonQuery();
    }

    long Number(string sql, params object?[] values)
    {
        using var cmd = Command(sql, values);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    T[] Read<T>(string sql, Func<SqliteDataReader, T> map, params object?[] values)
    {
        using var cmd = Command(sql, values);
        using var reader = cmd.ExecuteReader();
        List<T> results = [];
        while (reader.Read()) results.Add(map(reader));
        return results.ToArray();
    }

    T Atomic<T>(Func<T> operation)
    {
        using var tx = db.BeginTransaction();
        transaction = tx;
        try
        {
            var result = operation();
            tx.Commit();
            return result;
        }
        finally { transaction = null; }
    }

    public void Migrate()
    {
        // A v1 database must go through a dedicated importer, never an in-place migration.
        if (Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='schema_migrations'") == 0
            && Number("SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'") != 0)
            throw new InvalidDataException("Unrecognized database. Choose a fresh CHATS_DATA directory.");
        Run("PRAGMA journal_mode=WAL;");
        Atomic(() =>
        {
            Run("CREATE TABLE IF NOT EXISTS schema_migrations(version INTEGER PRIMARY KEY, installed INTEGER NOT NULL)");
            var version = Number("SELECT coalesce(max(version),0) FROM schema_migrations");
            if (version > 1) throw new InvalidOperationException("Database is newer than this binary.");
            if (version < 1)
            {
                using var source = typeof(Store).Assembly.GetManifestResourceStream("Chats.Migrations.001.sql")
                    ?? throw new InvalidOperationException("Missing migration.");
                using var reader = new StreamReader(source);
                Run(reader.ReadToEnd());
                Run("INSERT INTO schema_migrations VALUES(1,$p0)", Now);
            }
            return true;
        });
    }

    public bool Healthy() => Number("SELECT coalesce(max(version),0) FROM schema_migrations") == 1;
    public Identity? Authenticate(string key) =>
        Read("SELECT u.id,k.id,u.unlimited OR u.balance>0 FROM api_keys k JOIN users u ON u.id=k.user_id WHERE k.digest=$p0 AND k.enabled AND u.enabled",
            r => new Identity(r.GetInt64(0), r.GetInt64(1), r.GetBoolean(2)), Hash(key)).FirstOrDefault();

    const string Routes = """
        FROM models m JOIN channel_models b ON b.model_id=m.id JOIN channels c ON c.id=b.channel_id
        WHERE m.enabled AND c.enabled
        """;
    public ModelList Models() => new(Read("SELECT DISTINCT m.name " + Routes + " ORDER BY m.name", r => new ModelItem(r.GetString(0))));
    public Destination? Resolve(string name) =>
        Read("SELECT c.name,c.base_url,c.secret,b.upstream,m.input_price,m.output_price " + Routes +
             " AND m.name=$p0 ORDER BY b.priority DESC,c.id LIMIT 1",
            r => new Destination(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5)), name).FirstOrDefault();

    static long? Optional(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public Overview Snapshot(long before = 0) => new(
        Read("SELECT id,name,base_url,enabled,secret<>'' FROM channels ORDER BY id",
            r => new Channel(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4))),
        Read("SELECT id,name,input_price,output_price,enabled FROM models ORDER BY id",
            r => new Model(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetBoolean(4))),
        Read("SELECT model_id,channel_id,upstream,priority FROM channel_models ORDER BY priority DESC,channel_id",
            r => new Binding(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3))),
        Read("SELECT id,name,balance,unlimited,enabled FROM users ORDER BY id",
            r => new Account(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetBoolean(3), r.GetBoolean(4))),
        Read("SELECT id,user_id,name,prefix,enabled FROM api_keys ORDER BY id DESC",
            r => new KeyInfo(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetBoolean(4))),
        Read("SELECT hour,requests,errors,input,output,cost,duration_ms FROM hourly WHERE hour>=$p0 ORDER BY hour",
            r => new Hour(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6)), Now / 3600 * 3600 - 23 * 3600),
        Read("""
            SELECT l.id,l.created,u.name,l.model,l.channel,l.status,l.duration_ms,l.ttft_ms,l.input,l.output,l.cost,l.stream
            FROM usage_logs l JOIN users u ON u.id=l.user_id WHERE l.id<$p0 ORDER BY l.id DESC LIMIT 50
            """, r => new Entry(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5),
                r.GetInt64(6), Optional(r, 7), Optional(r, 8), Optional(r, 9), r.GetInt64(10), r.GetBoolean(11)), before > 0 ? before : long.MaxValue),
        Read("SELECT l.created,u.name,l.delta,l.balance,l.reason,l.usage_id FROM ledger l JOIN users u ON u.id=l.user_id ORDER BY l.id DESC LIMIT 50",
            r => new Movement(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4), Optional(r, 5))));

    static string Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl))
            throw new ArgumentException("Enter a valid name (1–128 characters).");
        return value.Trim();
    }

    long Save(long id, string insert, string update, params object?[] values)
    {
        if (id == 0)
        {
            Run(insert, values);
            return Number("SELECT last_insert_rowid()");
        }
        if (Run(update, [.. values, id]) != 1) throw new ArgumentException("Record not found.");
        return id;
    }

    public Result Change(string resource, Change x) => Atomic(() =>
    {
        switch (resource)
        {
            case "channels":
                if (!Uri.TryCreate(x.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
                    || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || x.Secret?.Any(char.IsControl) == true)
                    throw new ArgumentException("Use an HTTP(S) base URL without credentials, query or fragment.");
                return new Result(Save(x.Id,
                    "INSERT INTO channels(name,base_url,secret,enabled) VALUES($p0,$p1,coalesce($p2,''),$p3)",
                    "UPDATE channels SET name=$p0,base_url=$p1,secret=coalesce($p2,secret),enabled=$p3 WHERE id=$p4",
                    Text(x.Name), uri.AbsoluteUri.TrimEnd('/'), x.Secret, x.Enabled));
            case "models":
                if (x.InputPrice is < 0 or > 1000000000 || x.OutputPrice is < 0 or > 1000000000)
                    throw new ArgumentException("Price out of range.");
                return new Result(Save(x.Id,
                    "INSERT INTO models(name,input_price,output_price,enabled) VALUES($p0,$p1,$p2,$p3)",
                    "UPDATE models SET name=$p0,input_price=$p1,output_price=$p2,enabled=$p3 WHERE id=$p4",
                    Text(x.Name), x.InputPrice, x.OutputPrice, x.Enabled));
            case "bindings":
                Run("""
                    INSERT INTO channel_models VALUES($p0,$p1,$p2,$p3)
                    ON CONFLICT(model_id,channel_id) DO UPDATE SET upstream=excluded.upstream,priority=excluded.priority
                    """, x.ModelId, x.ChannelId, Text(x.Upstream), x.Priority);
                return new Result(x.ModelId);
            case "unbind":
                Run("DELETE FROM channel_models WHERE model_id=$p0 AND channel_id=$p1", x.ModelId, x.ChannelId);
                return new Result(x.ModelId);
            case "users":
                if (x.Id == 1) throw new ArgumentException("Owner is reserved.");
                return new Result(Save(x.Id, "INSERT INTO users(name,unlimited,enabled) VALUES($p0,$p1,$p2)",
                    "UPDATE users SET name=$p0,unlimited=$p1,enabled=$p2 WHERE id=$p3", Text(x.Name), x.Unlimited, x.Enabled));
            case "credit":
                if (x.Amount is 0 or > 1000000000000 or < -1000000000000) throw new ArgumentException("Invalid amount.");
                Post(x.UserId, x.Amount, null, "adjustment");
                return new Result(x.UserId);
            case "keys":
                string key = NewKey();
                Run("INSERT INTO api_keys(user_id,name,prefix,digest) VALUES($p0,$p1,$p2,$p3)", x.UserId, Text(x.Name), key[..15], Hash(key));
                return new Result(Number("SELECT last_insert_rowid()"), key);
            case "revoke":
                Run("UPDATE api_keys SET enabled=0 WHERE id=$p0", x.Id);
                return new Result(x.Id);
            default: throw new ArgumentException("Unknown operation.");
        }
    });

    void Post(long user, long amount, long? usage, string reason)
    {
        if (Run("UPDATE users SET balance=balance+$p0 WHERE id=$p1", amount, user) != 1)
            throw new ArgumentException("Unknown user.");
        Run("INSERT INTO ledger(user_id,created,delta,balance,usage_id,reason) SELECT id,$p1,$p2,balance,$p3,$p4 FROM users WHERE id=$p0",
            user, Now, amount, usage, reason);
    }

    public void Record(Identity owner, string model, Destination route, int status, long elapsed, Meter meter) => Atomic(() =>
    {
        long now = Now;
        long cost = status is >= 200 and < 300 && meter.Input.HasValue && meter.Output.HasValue
            ? (long)decimal.Ceiling(((decimal)meter.Input.Value * route.InputPrice + (decimal)meter.Output.Value * route.OutputPrice) / 1000000) : 0;
        Run("""
            INSERT INTO usage_logs(created,user_id,key_id,model,channel,status,duration_ms,ttft_ms,input,output,cost,stream)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11)
            """, now, owner.UserId, owner.KeyId, model, route.Channel, status, elapsed, meter.Ttft, meter.Input, meter.Output, cost, meter.Stream);
        if (cost > 0) Post(owner.UserId, -cost, Number("SELECT last_insert_rowid()"), "usage");
        Run("""
            INSERT INTO hourly VALUES($p0,1,$p1,$p2,$p3,$p4,$p5)
            ON CONFLICT(hour) DO UPDATE SET requests=requests+1,errors=errors+excluded.errors,
              input=input+excluded.input,output=output+excluded.output,cost=cost+excluded.cost,duration_ms=duration_ms+excluded.duration_ms
            """, now / 3600 * 3600, status >= 400 ? 1 : 0, meter.Input ?? 0, meter.Output ?? 0, cost, elapsed);
        return true;
    });
}
