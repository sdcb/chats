using System.Text.Json;

namespace Chats;

// No channel credentials, tokens, or request bodies cross the accounting boundary.
record Completion(int Status, long Duration, long? Input, long? Output, long? First,
    long Cached, long Written, long Retries, long QueueMs, bool Stream, bool Uncertain, bool Incomplete, bool Final);

sealed partial class Store
{
    public void PrepareHandoff() => Atomic(() =>
    {
        Run("""
            CREATE TABLE IF NOT EXISTS handoff(request TEXT PRIMARY KEY REFERENCES requests, model_id INTEGER NOT NULL,
                channel_id INTEGER NOT NULL, completion TEXT);
            """);
        return true;
    });

    public void Freeze(Running[] active) => Atomic(() =>
    {
        foreach (var a in active)
            Run("""
                INSERT OR IGNORE INTO handoff(request,model_id,channel_id)
                SELECT request,$p1,$p2 FROM requests WHERE request=$p0 AND state='active'
                """, a.Request, a.Model, a.Channel);
        return true;
    });

    public Running[] Inherited() => Read("""
        SELECT r.request,r.user_id,r.key_id,h.model_id,h.channel_id,r.created,r.protocol
        FROM handoff h JOIN requests r ON r.request=h.request WHERE r.state='active'
        """, r => new Running(r.GetString(0), r.GetInt64(1), Optional(r, 2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6)));

    public void SendCompletion(string id, Completion c) => Atomic(() =>
    {
        if (Run("UPDATE handoff SET completion=$p1 WHERE request=$p0 AND completion IS NULL",
            id, JsonSerializer.Serialize(c, Wire.Default.Completion)) == 0 &&
            Number("SELECT count(*) FROM requests WHERE request=$p0 AND state='active'", id) != 0)
            throw new InvalidDataException("Missing handoff reservation");
        return true;
    });

    public void UndoFreeze(IEnumerable<string> ids) => Atomic(() =>
    {
        foreach (var id in ids) Run("DELETE FROM handoff WHERE request=$p0 AND completion IS NULL", id);
        return true;
    });
    public bool Awaiting(string id) => Number("SELECT count(*) FROM handoff WHERE request=$p0", id) > 0;
    public bool HasMail() => Number("SELECT EXISTS(SELECT 1 FROM handoff WHERE completion IS NOT NULL)") > 0;
    public string[] Interrupted(bool startup) => Atomic(() =>
    {
        var expired = Read("""
            SELECT h.request FROM handoff h JOIN requests r ON r.request=h.request
            WHERE h.completion IS NULL AND (r.created<unixepoch()-2100 OR r.state!='active')
            """, r => r.GetString(0));
        foreach (var id in expired)
        {
            Run("DELETE FROM handoff WHERE request=$p0", id);
            Run("UPDATE requests SET state='pending',evidence='interrupted' WHERE request=$p0 AND state='active'", id);
        }
        if (startup) Run("UPDATE requests SET state='pending',evidence='interrupted' WHERE state='active' AND request NOT IN (SELECT request FROM handoff)");
        return expired;
    });

    public record Applied(string Id, long User, long? Key, long Released, Invoice Bill);
    public Applied[] Consume() => Atomic(() =>
    {
        var rows = Read("""
            SELECT r.request,r.user_id,r.key_id,r.model,r.channel,r.protocol,r.pricing,h.completion,r.reserved
            FROM handoff h JOIN requests r ON r.request=h.request WHERE h.completion IS NOT NULL LIMIT 256
            """, r => (Id: r.GetString(0), User: r.GetInt64(1), Key: Optional(r, 2), Model: r.GetString(3), Channel: r.GetString(4),
                Protocol: r.GetString(5), Price: Rates.Parse(r.GetString(6))!, Reserved: r.GetInt64(8), Result: JsonSerializer.Deserialize(r.GetString(7), Wire.Default.Completion)!));
        List<Applied> done = [];
        foreach (var row in rows)
        {
            var c = row.Result;
            var p = row.Price;
            var route = new Destination(row.Channel, "", "", "", p.Input ?? 0, p.Output ?? 0, 0, 0, 0, 1, 0, false, p);
            var meter = new Meter
            {
                Request = row.Id,
                Protocol = row.Protocol,
                Input = c.Input,
                Output = c.Output,
                Ttft = c.First,
                Cached = c.Cached,
                Written = c.Written,
                Retries = c.Retries,
                QueueMs = c.QueueMs,
                Stream = c.Stream,
                Uncertain = c.Uncertain,
                Incomplete = c.Incomplete,
                FinalUsage = c.Final
            };
            var bill = Calculate(route, c.Status, meter, Number("SELECT remainder FROM users WHERE id=$p0", row.User));
            done.Add(new(row.Id, row.User, row.Key, bill.State == "pending" ? 0 : row.Reserved, bill));
            Record(new Identity(row.User, row.Key, true), row.Model, route, c.Status, c.Duration, meter, bill);
            Run("DELETE FROM handoff WHERE request=$p0", row.Id);
        }
        return done.ToArray();
    });
}

static partial class Admission
{
    public static void Inherit(Running[] requests)
    {
        lock (Gate) foreach (var a in requests) Active.TryAdd(a.Request, a);
    }
}

sealed partial class Engine
{
    public void Freeze()
    {
        gate.EnterWriteLock();
        try
        {
            if (Draining || !Healthy) throw new InvalidOperationException("Not active");
            Flush().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            using var db = new Store(Path);
            db.Freeze(holds.Values.Select(x => x.Request).ToArray());
            Draining = true;
            DrainSignal.TrySetResult();
        }
        finally { gate.ExitWriteLock(); }
    }

    async Task Send(int status, long elapsed, Meter m)
    {
        using var db = new Store(Path);
        db.SendCompletion(m.Request, new Completion(status, elapsed, m.Input, m.Output, m.Ttft, m.Cached, m.Written,
            m.Retries, m.QueueMs, m.Stream, m.Uncertain, m.Incomplete, m.FinalUsage));
        // A durable inbox survives a successor crash. Never apply a timed-out charge twice.
        for (int i = 0; i < 300 && db.Awaiting(m.Request); i++) await Task.Delay(50);
    }

    public void Recover()
    {
        gate.EnterWriteLock();
        try
        {
            using var db = new Store(Path);
            db.UndoFreeze(holds.Keys);
            while (db.HasMail()) db.Consume();
            CurrentSite = db.LoadSite();
            Data = db.LoadCatalog();
            DrainSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Draining = false;
        }
        finally { gate.ExitWriteLock(); }
    }

    public void Activate()
    {
        using var db = new Store(Path);
        db.PrepareHandoff();
        db.Interrupted(true);
        while (db.HasMail()) db.Consume();
        CurrentSite = db.LoadSite();
        Data = db.LoadCatalog();
        Admission.Inherit(db.Inherited());
    }

    public async Task Receive(CancellationToken ct)
    {
        using var db = new Store(Path);
        long nextSweep = Environment.TickCount64;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Draining && (db.HasMail() || Environment.TickCount64 >= nextSweep))
                {
                    gate.EnterWriteLock();
                    try
                    {
                        if (Draining) continue;
                        if (Environment.TickCount64 >= nextSweep)
                        {
                            nextSweep = Environment.TickCount64 + 60000;
                            foreach (var id in db.Interrupted(false)) Admission.Exit(id);
                        }
                        if (db.HasMail())
                        {
                            Flush().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                            foreach (var row in db.Consume())
                            {
                                var wallet = Data.Users[row.User];
                                wallet.Balance -= row.Bill.Charge;
                                wallet.Carry = row.Bill.Carry;
                                wallet.Reserved -= row.Released;
                                if (row.Key is long id && Data.ById.TryGetValue(id, out var key))
                                {
                                    key.Budget -= row.Bill.Charge;
                                    key.Reserved -= row.Released;
                                }
                                Admission.Exit(row.Id);
                            }
                        }
                    }
                    finally { gate.ExitWriteLock(); }
                }
                await Task.Delay(50, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (InvalidOperationException) when (Draining) { continue; }
            catch (Exception ex)
            {
                Journal.SystemEvent("Settlement inbox " + ex.GetType().Name, 500);
                await Task.Delay(500);
            }
        }
    }
}
