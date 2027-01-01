using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;

record HistoryTotals(long Requests, long Errors, long Input, long Output, long Cost)
{
    public long Cached { get; set; }
    public long Written { get; set; }
    public long RetiredKeys { get; set; }
    public long Credits { get; set; }
    public long MissingMetadata { get; set; }
}

sealed class HistoryImport(DbConnection source, DbTransaction snapshot, HashSet<string> columns,
    Pricing pricing, Dictionary<long, long> users, Dictionary<long, long> owners)
{
    void Read(string sql, Action<DbDataReader> action)
    {
        using var command = source.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = sql;
        command.CommandTimeout = 300;
        using var rows = command.ExecuteReader();
        while (rows.Read()) action(rows);
    }
    static long Value(DbDataReader r, int n) => r.IsDBNull(n) ? 0 : Convert.ToInt64(r[n]);
    public HistoryTotals Measure(List<string> warnings)
    {
        HistoryTotals totals = new(0, 0, 0, 0, 0);
        if (!columns.Contains("logs.id")) warnings.Add("No logs table. Usage history unavailable.");
        else
        {
            Read("""
                SELECT count(*),sum(CASE WHEN type=5 THEN 1 ELSE 0 END),sum(prompt_tokens),sum(completion_tokens),sum(quota)
                FROM logs WHERE type IN (2,5)
                """, r => totals = new(Value(r, 0), Value(r, 1), Value(r, 2), Value(r, 3), pricing.Money(Value(r, 4))));
            if (totals.Requests > 0) warnings.Add("New API history uses outcome categories. Historical balances are reconstructed from recorded events and the current balance.");
        }
        return totals;
    }

    public void Copy(SqliteConnection db, HistoryTotals totals)
    {
        var channels = new Dictionary<long, string>();
        using var command = db.CreateCommand();
        void Run(string sql) { command.CommandText = sql; command.ExecuteNonQuery(); }
        command.CommandText = "SELECT id,name FROM channels";
        using (var r = command.ExecuteReader()) while (r.Read()) channels.Add(r.GetInt64(0), r.GetString(1));
        Run("PRAGMA foreign_keys=ON; PRAGMA cache_size=-65536; PRAGMA temp_store=FILE; CREATE TEMP TABLE credits(owner INTEGER,at INTEGER,amount INTEGER,reason TEXT)");
        void Credit(DbDataReader r, string reason)
        {
            if (!users.TryGetValue(Value(r, 0), out var user) || Value(r, 2) <= 0 || Value(r, 1) <= 0) return;
            using var c = db.CreateCommand();
            c.CommandText = "INSERT INTO credits VALUES($u,$at,$amount,$reason)";
            c.Parameters.AddWithValue("$u", user);
            c.Parameters.AddWithValue("$at", Value(r, 1));
            c.Parameters.AddWithValue("$amount", pricing.Money(Value(r, 2)));
            c.Parameters.AddWithValue("$reason", reason);
            c.ExecuteNonQuery();
            totals.Credits++;
        }
        bool Has(string table, params string[] fields) => fields.All(f => columns.Contains(table + "." + f));
        if (Has("top_ups", "user_id", "complete_time", "credit_quota", "status"))
            Read("SELECT user_id,complete_time,credit_quota FROM top_ups WHERE status='success'", r => Credit(r, "New API top-up"));
        if (Has("redemptions", "used_user_id", "redeemed_time", "quota", "status"))
            Read("SELECT used_user_id,redeemed_time,quota FROM redemptions WHERE status=3", r => Credit(r, "New API redemption"));
        if (totals.Requests == 0 && totals.Credits == 0) return;

        using var insert = db.CreateCommand();
        insert.CommandText = """
            INSERT INTO usage_logs(created,user_id,key_id,model,channel,status,duration_ms,ttft_ms,input,output,cost,stream,reference,kind,hits,writes,source_id,retired_key,saved)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18)
            """;
        for (int i = 0; i < 19; i++) insert.Parameters.AddWithValue("$" + i, DBNull.Value);
        void Set(int i, object? v) => insert.Parameters[i].Value = v ?? DBNull.Value;
        var expressions = new Dictionary<string, Price?>();
        long n = 0;
        string Optional(string name) => columns.Contains("logs." + name) ? name : "NULL";
        Run("BEGIN IMMEDIATE");
        if (totals.Requests > 0) Read($"""
            SELECT id,user_id,created_at,type,model_name,quota,prompt_tokens,completion_tokens,use_time,is_stream,
                   channel_id,token_id,{Optional("request_id")},{Optional("other")}
            FROM logs WHERE type IN (2,5) ORDER BY id
            """, r =>
        {
            long old = Value(r, 1), key = Value(r, 11), channel = Value(r, 10);
            if (!users.TryGetValue(old, out var user))
            {
                using var tombstone = db.CreateCommand();
                tombstone.CommandText = "INSERT INTO users(name,enabled) VALUES($name,0) RETURNING id";
                tombstone.Parameters.AddWithValue("$name", "[archived New API #" + old + "]");
                users[old] = user = (long)tombstone.ExecuteScalar()!;
            }
            bool active = owners.TryGetValue(key, out var owner) && owner == user;
            if (!active && key != 0) totals.RetiredKeys++;
            long hits = 0, writes = 0, first = 0;
            long? saved = null;
            string? protocol = null;
            try
            {
                using var json = JsonDocument.Parse(r[13].ToString()!);
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
                long Number(string k) => root.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var v) ? Math.Max(0, v) : 0;
                decimal? Ratio(string k) => root.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetDecimal(out var v) ? v : null;
                hits = Number("cache_tokens");
                writes = Math.Max(Number("cache_write_tokens"), Number("cache_creation_tokens"));
                first = Number("frt");
                if (root.TryGetProperty("request_path", out var path)) protocol = path.ToString().Split('?')[0] switch
                {
                    "/v1/chat/completions" or "/pg/chat/completions" => "chat",
                    "/v1/responses" => "responses",
                    "/v1/responses/compact" => "compact",
                    "/v1/messages" => "messages",
                    "/v1/embeddings" => "embeddings",
                    "/v1/completions" => "completions",
                    _ => null
                };
                if (Value(r, 3) == 2 && Value(r, 5) > 0 && root.TryGetProperty("expr_b64", out var encoded) && encoded.ValueKind == JsonValueKind.String && encoded.GetString() is { Length: > 0 and < 4096 } expr)
                {
                    if (!expressions.TryGetValue(expr, out var price))
                    {
                        price = Pricing.Tier(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(expr)), 1m);
                        if (expressions.Count < 256) expressions[expr] = price;
                    }
                    if (price != null && Ratio("group_ratio") is > 0 and decimal multiplier)
                        saved = (long)decimal.Round((decimal)hits * (price.Input - price.Read) * multiplier / 1000000);
                }
                else if (Value(r, 3) == 2 && Value(r, 5) > 0 && Ratio("model_ratio") is > 0 and decimal model && Ratio("cache_ratio") is >= 0 and <= 1 and decimal ratio && Ratio("group_ratio") is > 0 and decimal group)
                    saved = (long)decimal.Round(hits * (1 - ratio) * model * group * 1000000 / pricing.Scale);
            }
            catch (Exception ex) when (ex is JsonException or OverflowException or FormatException) { totals.MissingMetadata++; }
            totals.Cached = checked(totals.Cached + hits);
            totals.Written = checked(totals.Written + writes);
            Set(0, Value(r, 2)); Set(1, user); Set(2, active ? key : null); Set(3, r[4].ToString());
            Set(4, channels.GetValueOrDefault(channel, "#" + channel)); Set(5, Value(r, 3) == 2 ? 200 : 599);
            Set(6, checked(Math.Max(0, Value(r, 8)) * 1000)); Set(7, first > 0 ? first : null);
            Set(8, Value(r, 6)); Set(9, Value(r, 7)); Set(10, pricing.Money(Value(r, 5)));
            Set(11, !r.IsDBNull(9) && r.GetBoolean(9)); Set(12, r[12]); Set(13, protocol); Set(14, hits); Set(15, writes);
            Set(16, Value(r, 0)); Set(17, !active && key != 0 ? key : null); Set(18, saved);
            insert.ExecuteNonQuery();
            if (++n % 25000 == 0)
            {
                Run("COMMIT; BEGIN IMMEDIATE");
                Console.Error.WriteLine($"Imported {n:N0} / {totals.Requests:N0} requests");
            }
        });
        Console.Error.WriteLine($"Reconciling {n:N0} requests, {totals.RetiredKeys:N0} with archived keys, {totals.Credits:N0} credits, {totals.MissingMetadata:N0} unreadable metadata records.");
        Run("""
            DELETE FROM ledger;
            CREATE TEMP TABLE events(owner INTEGER,at INTEGER,amount INTEGER,usage INTEGER,reason TEXT);
            INSERT INTO events SELECT * FROM (SELECT owner,at,amount,NULL,reason FROM credits);
            INSERT INTO events SELECT user_id,created,-cost,id,'New API usage' FROM usage_logs WHERE cost<>0;
            INSERT INTO events
            SELECT u.id,coalesce(e.first,unixepoch())-1,u.balance-coalesce(e.net,0),NULL,'New API opening adjustment'
            FROM users u LEFT JOIN (SELECT owner,min(at) AS first,sum(amount) AS net FROM events GROUP BY owner) e ON e.owner=u.id
            WHERE u.balance<>coalesce(e.net,0);
            INSERT INTO ledger(user_id,created,delta,balance,usage_id,reason)
            SELECT owner,at,amount,sum(amount) OVER(PARTITION BY owner ORDER BY at,rowid ROWS UNBOUNDED PRECEDING),usage,reason
            FROM events ORDER BY at,rowid;
            DROP TABLE events;
            INSERT INTO hourly SELECT bucket,sum(calls),sum(errors),sum(input),sum(output),sum(cost),0 FROM activity GROUP BY bucket;
            UPDATE hourly SET duration_ms=(SELECT sum(duration_ms) FROM usage_logs WHERE created>=hour AND created<hour+3600);
            INSERT INTO daily SELECT hour/86400*86400,sum(requests),sum(errors),sum(input),sum(output),sum(cost),sum(duration_ms) FROM hourly GROUP BY 1;
            COMMIT;
            """);
    }

    public void Verify(SqliteConnection db, HistoryTotals t)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT count(*),sum(status>=400),sum(input),sum(output),sum(cost),sum(hits),sum(writes),
              (SELECT sum(calls) FROM activity),(SELECT sum(cost) FROM activity),
              (SELECT count(*) FROM users WHERE balance<>coalesce((SELECT sum(delta) FROM ledger WHERE user_id=users.id),0)),
              (SELECT count(*) FROM usage_logs l LEFT JOIN ledger b ON b.usage_id=l.id WHERE l.cost<>coalesce(-b.delta,0))
            FROM usage_logs
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        long[] expected = [t.Requests, t.Errors, t.Input, t.Output, t.Cost, t.Cached, t.Written, t.Requests, t.Cost, 0, 0];
        for (int i = 0; i < expected.Length; i++) if (Value(r, i) != expected[i]) throw new ImportError("Historical reconciliation failed at check " + (i + 1));
        Console.Error.WriteLine($"Verified {t.Requests:N0} requests, {t.Input:N0} input, {t.Output:N0} output, {t.Cached:N0} cached, {t.Written:N0} written, {t.Cost / 1000000m} billing units.");
    }
}
