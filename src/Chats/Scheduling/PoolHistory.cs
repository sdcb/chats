using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Chats;

record PoolPoint(long Time, int Target, int Limit, int Peak, int Waiting, Dictionary<string,long> Counts,
    long? P50, long? P95, long? P99, double? Ttft, double? Tps);
record PoolUser(long User, PoolPoint Stats);
record PoolReport(PoolPoint[] Points, PoolUser[] Users, PoolPoint Total);

sealed class PoolBucket
{
    public int Target { get; set; }
    public int Limit { get; set; }
    public int Peak { get; set; }
    public int Waiting { get; set; }
    public Dictionary<string,long> Counts { get; set; } = [];
    public Dictionary<long,long> Wait { get; set; } = [];
    public long Ttft { get; set; }
    public long Firsts { get; set; }
    public double Tps { get; set; }
    public long Speeds { get; set; }

    public void Merge(PoolBucket b)
    {
        Target = b.Target; Limit = b.Limit;
        Peak = Math.Max(Peak,b.Peak);
        Waiting = Math.Max(Waiting,b.Waiting);
        foreach (var (k,n) in b.Counts) Counts[k] = Counts.GetValueOrDefault(k) + n;
        foreach (var (k,n) in b.Wait) Wait[k] = Wait.GetValueOrDefault(k) + n;
        Ttft += b.Ttft; Firsts += b.Firsts; Tps += b.Tps; Speeds += b.Speeds;
    }
    public PoolPoint Point(long time)
    {
        var waits = Wait.OrderBy(x => x.Key).ToArray();
        long n = Wait.Values.Sum();
        long? Percentile(int p)
        {
            long rank = (n*p+99)/100;
            foreach (var (ms,count) in waits) if ((rank -= count) <= 0) return ms;
            return null;
        }
        return new(time,Target,Limit,Peak,Waiting,Counts,Percentile(50),Percentile(95),Percentile(99),
            Firsts == 0 ? null : Math.Round((double)Ttft/Firsts,1), Speeds == 0 ? null : Math.Round(Tps/Speeds,1));
    }
}

static class PoolHistory
{
    readonly record struct Key(long At,string Name,string Mode);
    sealed class Slice
    {
        public readonly PoolBucket Total = new();
        public readonly Dictionary<long,PoolBucket> Users = [];
        public PoolBucket User(long id) => Users.TryGetValue(id,out var b) ? b : Users[id] = new();
    }
    static readonly Lock gate = new();
    static readonly Lock transfer = new();
    static readonly Dictionary<Key,Slice> pending = [];
    static long sampled = -1;
    static long Minute => Store.Now / 60 * 60;
    static Slice Get(Pool p)
    {
        Key k = new(Minute,p.Name,p.Mode);
        if (!pending.TryGetValue(k,out var s))
        {
            // Bound memory if the diagnostics database stays offline.
            if (pending.Count >= 2048) pending.Remove(pending.Keys.First());
            pending[k] = s = new();
        }
        s.Total.Target = p.Target; s.Total.Limit = p.Limit;
        return s;
    }
    public static void Peak(Pool p,int active,int waiting)
    {
        lock (gate)
        {
            var b = Get(p).Total;
            b.Peak = Math.Max(b.Peak,active);
            b.Waiting = Math.Max(b.Waiting,waiting);
        }
    }
    public static void Decide(Pool p,long user,string result,long? wait)
    {
        void Add(PoolBucket b)
        {
            b.Counts[result] = b.Counts.GetValueOrDefault(result)+1;
            if (wait is long ms)
            {
                // Sparse millisecond histogram, coarser above one second.
                if (ms > 1000) ms = (ms+99)/100*100;
                b.Wait[ms] = b.Wait.GetValueOrDefault(ms)+1;
            }
        }
        lock (gate) { var s = Get(p); Add(s.Total); Add(s.User(user)); }
    }
    public static void Complete(Pool[] pools,long user,LogRow row)
    {
        void Add(PoolBucket b)
        {
            if (row.Ttft is long ms) { b.Ttft += ms; b.Firsts++; }
            if (row.Tps is double speed) { b.Tps += speed; b.Speeds++; }
        }
        lock (gate) foreach (var p in pools) { var s = Get(p); Add(s.Total); Add(s.User(user)); }
    }

    // Journal worker only. Keep SQLite operations outside the admission and accumulator locks.
    public static void Flush(SqliteConnection db,bool final)
    {
        var now = Minute;
        if (!final && sampled == now) return;
        if (!final && Engine.Live?.Data?.Pools is { Length: > 0 } pools)
        {
            var active = Admission.Snapshot().Item1;
            var waiting = Admission.Pending();
            foreach (var p in pools.Where(p => p.Mode != "off"))
                Peak(p,active.Count(p.Matches),waiting.Count(q=>q.Pools.Contains(p.Name)));
        }
        lock (transfer)
        {
            KeyValuePair<Key,Slice>[] ready;
            lock (gate) ready = pending.Where(x => final || x.Key.At < now).ToArray();
            using var tx = db.BeginTransaction();
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM pool_minutes WHERE minute < $cut";
            cmd.Parameters.AddWithValue("$cut",now-30*86400);
            cmd.ExecuteNonQuery();
            foreach (var (k,s) in ready)
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO pool_minutes VALUES($at,$pool,$mode,$stats,$users)";
                cmd.Parameters.AddWithValue("$at",k.At);
                cmd.Parameters.AddWithValue("$pool",k.Name);
                cmd.Parameters.AddWithValue("$mode",k.Mode);
                cmd.Parameters.AddWithValue("$stats",JsonSerializer.Serialize(s.Total,Wire.Default.PoolBucket));
                cmd.Parameters.AddWithValue("$users",JsonSerializer.Serialize(s.Users,Wire.Default.DictionaryInt64PoolBucket));
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            lock (gate) foreach (var pair in ready) pending.Remove(pair.Key);
            sampled = now;
        }
    }
    public static PoolReport Read(string path,string pool,string mode,int minutes,bool byUser)
    {
        if (pool.Length == 0 || mode is not ("shadow" or "enforce") || minutes is not (60 or 360 or 1440 or 10080 or 43200))
            throw new ArgumentException("Invalid history selection.");
        long step = minutes switch { 60 => 60, 360 => 120, 1440 => 300, 10080 => 1800, _ => 7200 };
        long since = Minute-(minutes-1)*60;
        Dictionary<long,PoolBucket> points = [], users = [];
        PoolBucket total = new();
        void Merge(long at,PoolBucket b,Dictionary<long,PoolBucket>? people)
        {
            long t = at / step * step;
            if (!points.TryGetValue(t,out var point)) points[t] = point = new();
            point.Merge(b); total.Merge(b);
            if (people == null) return;
            foreach (var (id,stats) in people)
            {
                if (!users.TryGetValue(id,out var u)) users[id] = u = new();
                u.Merge(stats);
            }
        }
        // Establish a consistent WAL snapshot and copy the current minute before a flush can move it.
        using var db = Journal.Connect(Journal.FileName(path),true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT minute,stats,"+(byUser ? "users" : "NULL")+" FROM pool_minutes WHERE pool=$pool AND mode=$mode AND minute >= $at ORDER BY minute";
        cmd.Parameters.AddWithValue("$pool",pool);
        cmd.Parameters.AddWithValue("$mode",mode);
        cmd.Parameters.AddWithValue("$at",since);
        SqliteDataReader reader;
        List<(long At,Slice Slice)> recent = [];
        lock (transfer)
        {
            reader = cmd.ExecuteReader();
            lock (gate) foreach (var (k,s) in pending)
            {
                if (k.Name != pool || k.Mode != mode || k.At < since) continue;
                var copy = new Slice();
                copy.Total.Merge(s.Total);
                if (byUser) foreach (var (id,b) in s.Users) copy.User(id).Merge(b);
                recent.Add((k.At,copy));
            }
        }
        using (reader) while (reader.Read())
            Merge(reader.GetInt64(0),JsonSerializer.Deserialize(reader.GetString(1),Wire.Default.PoolBucket)!,
                byUser ? JsonSerializer.Deserialize(reader.GetString(2),Wire.Default.DictionaryInt64PoolBucket) : null);
        foreach (var (at,s) in recent) Merge(at,s.Total,s.Users);
        return new(points.OrderBy(x=>x.Key).Select(x=>x.Value.Point(x.Key)).ToArray(),
            users.Select(x=>new PoolUser(x.Key,x.Value.Point(0))).ToArray(), total.Point(0));
    }
}
