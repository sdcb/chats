using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace Chats;

sealed partial class Store : IDisposable
{
    // SQLite permits one writer per database. Queue local writers before BEGIN IMMEDIATE
    // to avoid long busy-handler backoffs. Cross-process coordination stays with SQLite.
    static readonly SemaphoreSlim GatewayWriter = new(1, 1), HistoryWriter = new(1, 1);
    readonly SemaphoreSlim writer;
    readonly SqliteConnection db;
    SqliteTransaction? transaction;
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    public static string NewKey() => "sk-chats-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    public Store(string path, bool readOnly = false)
    {
        writer = Path.GetFileName(path) == "chats.db" ? HistoryWriter : GatewayWriter;
        db = new(new SqliteConnectionStringBuilder { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, ForeignKeys = true, DefaultTimeout = 5 }.ToString());
        db.Open();
        using var timeout = Command("PRAGMA busy_timeout=5000;");
        timeout.ExecuteNonQuery();
    }

    // Only the dedicated batch writer reuses commands. The set of statements is fixed.
    readonly Dictionary<string, SqliteCommand> prepared = [];
    public void Dispose()
    {
        foreach (var cmd in prepared.Values) cmd.Dispose();
        db.Dispose();
    }

    SqliteCommand BatchCommand(string sql, object?[] values)
    {
        if (!prepared.TryGetValue(sql, out var cmd))
        {
            cmd = Command(sql, values);
            cmd.Prepare();
            prepared.Add(sql, cmd);
        }
        else
        {
            cmd.Transaction = transaction;
            for (int i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
        }
        return cmd;
    }

    SqliteCommand Command(string sql, params object?[] values)
    {
        if (Perf.Inference.Value) Interlocked.Increment(ref Perf.Commands);
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = transaction;
        for (int i = 0; i < values.Length; i++)
            cmd.Parameters.AddWithValue("$p" + i, values[i] ?? DBNull.Value);
        return cmd;
    }

    int Run(string sql, params object?[] values)
    {
        if (batching) return BatchCommand(sql, values).ExecuteNonQuery();
        using var cmd = Command(sql, values);
        if (transaction != null) return cmd.ExecuteNonQuery();
        writer.Wait();
        try { return cmd.ExecuteNonQuery(); }
        finally { writer.Release(); }
    }

    long Number(string sql, params object?[] values)
    {
        if (batching) return (long)(BatchCommand(sql, values).ExecuteScalar() ?? 0L);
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
        if (transaction != null) return operation();
        writer.Wait();
        try { return Transact(operation); }
        finally { writer.Release(); }
    }

    T Transact<T>(Func<T> operation)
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

    static KeyVault vault = null!;
    public void OpenVault(string folder) => Atomic(() =>
    {
        var stored = Read("SELECT value FROM preferences WHERE name='vault'", r => r.GetString(0)).SingleOrDefault();
        vault = new KeyVault(folder, stored != null);
        if (stored != null && stored != vault.Fingerprint) throw new InvalidDataException("Mismatched workspace.key or CHATS_MASTER_KEY.");
        if (stored == null)
        {
            if (!File.Exists(Path.Combine(folder, KeyVault.FileName))) vault.Save(folder);
            Run("INSERT INTO preferences VALUES('vault',$p0)", vault.Fingerprint);
        }
        return true;
    });

    public Identity? Authenticate(string key) =>
        Read("SELECT u.id,k.id,u.unlimited OR u.balance>0,u.name FROM api_keys k JOIN users u ON u.id=k.user_id WHERE (k.digest=$p0 OR (k.imported AND k.digest=$p1)) AND k.enabled AND u.enabled AND (k.expires IS NULL OR k.expires>unixepoch())",
            r => new Identity(r.GetInt64(0), r.GetInt64(1), r.GetBoolean(2), UserRole.User, r.GetString(3)), Hash(key), key.StartsWith("sk-", StringComparison.Ordinal) ? null : Hash("sk-" + key)).SingleOrDefault();

    static long? Optional(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public string? CurrencySymbol() => Read("SELECT value FROM preferences WHERE name='currency'", r => r.GetString(0)).FirstOrDefault();
    public Overview Snapshot(long before = 0, string user = "", string model = "", string channel = "", bool activity = true) => new(
        Read("SELECT id,name,base_url,enabled,secret<>'',protocols,timeout,retry,health_url,capability_revision,(SELECT latency FROM probes WHERE channel=channels.id AND status BETWEEN 200 AND 299 ORDER BY created DESC,protocol LIMIT 1) FROM channels ORDER BY id",
            r => new Channel(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4), r.GetString(5), r.GetInt32(6), r.GetBoolean(7), Str(r, 8), r.GetInt64(9),
 Read("SELECT DISTINCT upstream FROM capabilities WHERE channel=$p0 ORDER BY upstream", q => q.GetString(0), r.GetInt64(0)), Optional(r, 10))),
        Read("SELECT id,name,input_price,output_price,enabled,rates,context,display,description,listed FROM models ORDER BY id",
            r => new Model(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetBoolean(4), Rates.Parse(Str(r, 5)), r.GetInt32(6), Str(r, 7),
                Read("SELECT user_id FROM grants WHERE model_id=$p0", g => g.GetInt64(0), r.GetInt64(0)), Str(r, 8), r.IsDBNull(9) ? null : r.GetBoolean(9))),
        Read("SELECT b.model_id,b.channel_id,b.upstream,b.priority,b.weight,b.protocols,b.rates,c.protocols FROM channel_models b JOIN channels c ON b.channel_id=c.id ORDER BY b.priority DESC,b.channel_id,b.model_id",
            r => new Binding(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5), Rates.Parse(Str(r, 6)),
                PolicyFor(r.GetInt64(1), r.GetString(2), r.GetString(7), r.GetString(5)).Allowed)),
        Read("SELECT id,name,balance,unlimited,enabled,role,email FROM users ORDER BY id", AccountRow),
        [],
        !activity ? [] : Read("SELECT hour,requests,errors,input,output,cost,duration_ms FROM hourly WHERE hour>=$p0 ORDER BY hour",
            r => new Hour(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6)), Now / 3600 * 3600 - 23 * 3600),
        !activity ? [] : Read("""
            SELECT l.id,l.created,u.name,l.model,l.channel,l.status,l.duration_ms,l.ttft_ms,l.input,l.output,l.cost,l.stream,r.request,r.protocol,r.cached,r.expense,r.retries,r.queue_ms,r.state,r.evidence
            FROM usage_logs l JOIN users u ON u.id=l.user_id LEFT JOIN requests r ON r.usage_id=l.id WHERE l.id<$p0 AND ($p1='' OR u.name=$p1) AND ($p2='' OR l.model=$p2) AND ($p3='' OR l.channel=$p3) ORDER BY l.id DESC LIMIT 50
            """, r => new Entry(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5),
                r.GetInt64(6), Optional(r, 7), Optional(r, 8), Optional(r, 9), r.GetInt64(10), r.GetBoolean(11), Str(r, 12), Str(r, 13), Optional(r, 14) ?? 0, Optional(r, 15) ?? 0, Optional(r, 16) ?? 0, Optional(r, 17) ?? 0, Str(r, 18), Str(r, 19)), before > 0 ? before : long.MaxValue, user, model, channel),
        !activity ? [] : Read("SELECT l.created,u.name,l.delta,l.balance,l.reason,l.usage_id FROM ledger l JOIN users u ON u.id=l.user_id ORDER BY l.id DESC LIMIT 50",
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

    public void RequireCurrentRole(Identity actor)
    {
        if (Number("SELECT count(*) FROM users WHERE id=$p0 AND role=$p1 AND enabled", actor.UserId, (int)actor.Role) != 1)
            throw new UnauthorizedAccessException();
    }
    void RequireAccountAccess(Identity actor, long target)
    {
        if (!actor.Root && Number("SELECT count(*) FROM users WHERE id=$p0 AND role=1", target) != 1)
            throw new UnauthorizedAccessException();
    }

    public Result Change(string resource, Change x, Identity actor) => Atomic(() =>
    {
        if (resource is "keys" or "revoke" or "key-status" or "delete-key" or "copy-key")
        {
            if (resource == "keys" && x.UserId != actor.UserId) throw new UnauthorizedAccessException();
            if ((resource != "keys" || x.Id != 0) && Number("SELECT count(*) FROM api_keys WHERE user_id=$p0 AND id=$p1 AND deleted IS NULL", actor.UserId, x.Id) != 1)
                throw new UnauthorizedAccessException();
        }
        else
        {
            if (!actor.Admin) throw new UnauthorizedAccessException();
            RequireCurrentRole(actor);
            if (resource == "users")
            {
                var prior = x.Id == 0 ? UserRole.User : (UserRole)Number("SELECT role FROM users WHERE id=$p0", x.Id);
                if (x.Role != null && x.Admin != null && x.Admin != (x.Role != UserRole.User))
                    throw new ArgumentException("Conflicting role and admin flag.");
                // Legacy clients can request Admin, never Root. Omitted roles preserve the existing value.
                var role = x.Role ?? (x.Admin switch
                {
                    true => prior == UserRole.Root ? prior : UserRole.Admin,
                    false => UserRole.User,
                    null => prior
                });
                if (role is not (UserRole.User or UserRole.Admin or UserRole.Root)) throw new ArgumentException("Invalid role.");
                if (!actor.Root && (prior != UserRole.User || role != UserRole.User)) throw new UnauthorizedAccessException();
                if (x.Id == actor.UserId && (role != prior || !x.Enabled)) throw new UnauthorizedAccessException();
                x = x with { Role = role };
            }
            if (resource == "credit") RequireAccountAccess(actor, x.UserId);
        }
        if (resource == "channels" && (x.Revision != null || x.Reviews != null) &&
           (x.Id == 0 ? 0 : Revision(x.Id)) != x.Revision) throw new ArgumentException("Channel changed. Reopen the editor.");
        var result = Configure(resource, x, Apply(resource, x));
        if (resource == "channels")
        {
            var saved = Targets(result.Id).Single();
            if (x.Reviews is { Length: > 0 })
            {
                if (x.Reviews.Length > 128) throw new ArgumentException("Too many models.");
                foreach (var review in x.Reviews)
                {
                    var probes = DraftChecks.Read(review, saved, x.Id, x.Revision!.Value, actor.UserId);
                    SaveRules(new(result.Id, review.Model, "apply", saved.Revision, review.Overrides), review.Model, probes, actor.UserId);
                }
            }
            Run("UPDATE channels SET capability_revision=capability_revision+1 WHERE id=$p0", result.Id);
        }
        Audit(actor.UserId, resource == "delete-pool" ? "removed:" + x.Name : resource, result.Id);
        return result;
    });

    Result Apply(string resource, Change x)
    {
        switch (resource)
        {
            case "policy": return SetPolicy(x);
            case "delete-policy":
                if (Run("DELETE FROM policies WHERE scope=$p0 AND target=$p1", x.Scope, x.Target) != 1) throw new ArgumentException("Unknown policy.");
                return new Result(x.Target);
            case "delete-pool":
                if (Run("DELETE FROM pools WHERE name=$p0", Text(x.Name)) != 1) throw new ArgumentException("Unknown pool.");
                return new Result(0);
            case "channel-status":
                if (Run("UPDATE channels SET enabled=$p0, capability_revision=capability_revision+1 WHERE id=$p1 AND capability_revision=$p2",
                    x.Enabled, x.Id, x.Revision) != 1)
                    throw new ArgumentException("Channel changed. Refresh and retry.");
                return new(x.Id);
            case "model-status":
                if (Run("UPDATE models SET enabled=$p0 WHERE id=$p1 AND enabled<>$p0", x.Enabled, x.Id) != 1)
                    throw new ArgumentException("Model changed. Refresh and retry.");
                return new(x.Id);
            case "channels":
                string url = DraftChecks.Endpoint(x.BaseUrl, x.Secret);
                if (x.Id != 0 && x.Secret == null && Number("SELECT count(*) FROM channels WHERE id=$p0 AND base_url<>$p1 AND secret<>''", x.Id, url) > 0)
                    throw new ArgumentException("Replace or clear the key when changing endpoint.");
                return new Result(Save(x.Id,
                    "INSERT INTO channels(name,base_url,secret,enabled,protocols) VALUES($p0,$p1,coalesce($p2,''),$p3,'')",
                    "UPDATE channels SET name=$p0,base_url=$p1,secret=coalesce($p2,secret),enabled=$p3 WHERE id=$p4",
                    Text(x.Name), url, x.Secret, x.Enabled));
            case "models":
                if (x.InputPrice is < 0 or > 1000000000 || x.OutputPrice is < 0 or > 1000000000)
                    throw new ArgumentException("Price out of range.");
                return new Result(Save(x.Id,
                    "INSERT INTO models(name,input_price,output_price,enabled) VALUES($p0,$p1,$p2,$p3)",
                    "UPDATE models SET name=$p0,input_price=$p1,output_price=$p2,enabled=$p3 WHERE id=$p4",
                    Text(x.Name), x.InputPrice, x.OutputPrice, x.Enabled));
            case "bindings":
                Run("""
                    INSERT INTO channel_models(model_id,channel_id,upstream,priority) VALUES($p0,$p1,$p2,$p3)
                    ON CONFLICT(model_id,channel_id) DO UPDATE SET upstream=excluded.upstream,priority=excluded.priority
                    """, x.ModelId, x.ChannelId, Text(x.Upstream), x.Priority);
                return new Result(x.ModelId);
            case "unbind":
                Run("DELETE FROM channel_models WHERE model_id=$p0 AND channel_id=$p1", x.ModelId, x.ChannelId);
                return new Result(x.ModelId);
            case "users":
                if (x.Id == 1) throw new ArgumentException("Owner is reserved.");
                var user = Save(x.Id, "INSERT INTO users(name,unlimited,enabled) VALUES($p0,$p1,$p2)",
                    "UPDATE users SET name=$p0,unlimited=$p1,enabled=$p2 WHERE id=$p3", Text(x.Name), x.Unlimited, x.Enabled);
                Run("UPDATE users SET role=$p0,email=$p1,password=coalesce($p2,password) WHERE id=$p3", (int)x.Role!.Value, x.Email,
                    string.IsNullOrEmpty(x.Password) ? null : Encode(x.Password), user);
                Run("DELETE FROM sessions WHERE user_id=$p0", user);
                return new Result(user);
            case "credit":
                if (x.Amount is 0 or > 1000000000000 or < -1000000000000) throw new ArgumentException("Invalid amount.");
                Post(x.UserId, x.Amount, null, "adjustment");
                return new Result(x.UserId);
            case "keys":
                if (x.Expires <= Now) throw new ArgumentException("Expiry must be in the future.");
                if (x.Budget < 0 || x.AllowedModels?.Any(m => string.IsNullOrWhiteSpace(m)) == true) throw new ArgumentException("Invalid key restrictions.");
                var models = x.AllowedModels == null ? null : System.Text.Json.JsonSerializer.Serialize(x.AllowedModels, Wire.Default.StringArray);
                if (x.Id != 0)
                {
                    if (Run("UPDATE api_keys SET name=$p0,expires=$p1,budget=$p2,models=$p3 WHERE id=$p4 AND budget IS $p5", Text(x.Name), x.Expires, x.Budget, models, x.Id, x.PreviousBudget) != 1)
                        throw new ArgumentException("Key budget changed. Refresh before editing.");
                    return new Result(x.Id);
                }
                string key = NewKey();
                Run("INSERT INTO api_keys(user_id,name,prefix,digest,expires,budget,models,protected_key,suffix,created) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,unixepoch())", x.UserId, Text(x.Name), key[..15], Hash(key), x.Expires, x.Budget,
                    models, vault.Protect(key, x.UserId, Hash(key)), key[^4..]);
                return new Result(Number("SELECT last_insert_rowid()"), key);
            case "copy-key":
                return Read("SELECT protected_key,user_id,digest FROM api_keys WHERE id=$p0 AND protected_key IS NOT NULL", r =>
                    new Result(x.Id, vault.Reveal(r.GetString(0), r.GetInt64(1), r.GetString(2))), x.Id).SingleOrDefault() ?? throw new KeyNotFoundException();
            case "delete-key":
                Run("UPDATE api_keys SET enabled=0,deleted=unixepoch(),protected_key=NULL WHERE id=$p0", x.Id);
                return new Result(x.Id);
            case "key-status":
            case "revoke":
                if (Run("UPDATE api_keys SET enabled=$p0 WHERE id=$p1 AND (NOT restricted OR NOT $p0)", resource == "key-status" && x.Enabled, x.Id) != 1)
                    throw new ArgumentException("Restricted key. Create a new key with supported limits.");
                return new Result(x.Id);
            default: throw new ArgumentException("Unknown operation.");
        }
    }

    void Post(long user, long amount, long? usage, string reason)
    {
        if (Run("UPDATE users SET balance=balance+$p0 WHERE id=$p1", amount, user) != 1)
            throw new ArgumentException("Unknown user.");
        Run("INSERT INTO ledger(user_id,created,delta,balance,usage_id,reason) SELECT id,$p1,$p2,balance,$p3,$p4 FROM users WHERE id=$p0",
            user, Now, amount, usage, reason);
    }

}
