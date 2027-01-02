using System.Text.Json;

namespace Chats;

record Receipt(string Request, string Protocol, string State, long? Input, long? Output, long Cached, long Written, long Charge, long DurationMs, long? TtftMs, long Retries);
record Pending(string Request, long UserId, long Created, long Reserved, string Model, string Channel, string State, string Pricing);

sealed partial class Store
{
    public static long Hold(Rates price, string protocol)
    {
        bool paid = price.Input > 0 || price.Output > 0 || price.Read > 0 || price.Write > 0 || price.Fee > 0;
        return protocol == "count" || !paid ? 0 : Math.Max(Math.Max(1, price.Fee), price.Hold ?? 0);
    }

    public void Reserve(Identity caller, string model, Destination route, Meter meter)
    {
        var price = route.Price;
        long hold = Hold(price, meter.Protocol);
        Run("""
            INSERT INTO requests(request,user_id,created,protocol,state,reserved,pricing,model,channel,key_id)
            VALUES($p0,$p1,$p2,$p3,'active',$p4,$p5,$p6,$p7,$p8)
            ON CONFLICT(request) DO UPDATE SET reserved=excluded.reserved,pricing=excluded.pricing,channel=excluded.channel
            WHERE state='active'
            """, meter.Request, caller.UserId, Now, meter.Protocol, hold, price.Serialize(), model, route.Channel, caller.KeyId);
    }

    public static Invoice Calculate(Destination route, int status, Meter meter, long carry)
    {
        bool count = meter.Protocol == "count", success = status is >= 200 and < 300;
        bool complete = meter.Input.HasValue && meter.Output.HasValue && !meter.Incomplete;
        var price = route.Price;
        bool needsTokens = price.Input > 0 || price.Output > 0 || price.Read > 0 || price.Write > 0 || price.ExpenseInput > 0 ||
            price.ExpenseOutput > 0 || price.ExpenseRead > 0 || price.ExpenseWrite > 0;
        bool billable = success || meter.FinalUsage && complete;
        bool missing = !count && ((success && (!complete && needsTokens || meter.Incomplete)) || meter.Uncertain && !(meter.FinalUsage && complete));
        bool pending = missing && RuntimeOptions.MissingUsage == "pending";
        string state = pending ? "pending" : billable && !missing ? "settled" : "released";
        string evidence = missing ? "missing" : !success && billable ? "partial" : "upstream";
        long charge = 0, expense = 0;
        long cached = meter.Cached, written = meter.Written;
        long input = meter.Input ?? 0, output = meter.Output ?? 0;
        if (meter.Protocol == "messages") input += cached + written;
        cached = Math.Min(input, cached);
        written = Math.Min(input - cached, written);
        if (billable && !missing && !count)
        {
            decimal raw = (decimal)(input - cached - written) * route.InputPrice + (decimal)cached * (price.Read ?? route.InputPrice)
                + (decimal)written * (price.Write ?? route.InputPrice) + (decimal)output * route.OutputPrice;
            // Carry fractional micro-units across calls. Never round each tiny cache hit up independently.

            charge = (long)decimal.Ceiling((raw + carry) / 1000000) + price.Fee;
            carry = (long)(raw + carry - (charge - price.Fee) * 1000000m);
            expense = (long)decimal.Ceiling(((decimal)(input - cached - written) * price.ExpenseInput + (decimal)cached * price.ExpenseRead
                + (decimal)written * price.ExpenseWrite + (decimal)output * price.ExpenseOutput) / 1000000) + price.ExpenseFee;
        }
        meter.Charge = charge;
        meter.TotalInput = meter.Input == null ? null : input;
        return new(state, evidence, charge, expense, input, output, cached, written, carry,
            billable && !missing ? (long)((decimal)cached * (route.InputPrice - (price.Read ?? route.InputPrice)) / 1000000m) : null);
    }

    public void Record(Identity owner, string model, Destination route, int status, long elapsed, Meter meter, Invoice bill)
    {
        if (Number("SELECT count(*) FROM requests WHERE request=$p0 AND state='active'", meter.Request) != 1) return;
        var (state, evidence, charge, expense, input, output, cached, written, carry, saved) = bill;
        long now = Now;
        if (!batching) Run("UPDATE users SET remainder=$p0 WHERE id=$p1", carry, owner.UserId);
        Run("""
            INSERT INTO usage_logs(created,user_id,key_id,model,channel,status,duration_ms,ttft_ms,input,output,cost,stream,reference,kind,hits,writes,saved)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,$p11,$p12,$p13,$p14,$p15,$p16)
            """, now, owner.UserId, owner.KeyId, model, route.Channel, status, elapsed, meter.Ttft, meter.Input == null ? null : input, meter.Output, charge, meter.Stream,
            meter.Request, meter.Protocol, cached, written, saved);
        long usage = Number("SELECT last_insert_rowid()");
        Run("""
            UPDATE requests SET usage_id=$p0,state=$p1,cached=$p2,written=$p3,expense=$p4,retries=$p5,queue_ms=$p6,evidence=$p8
            WHERE request=$p7
            """, usage, state, cached, written, expense, meter.Retries, meter.QueueMs, meter.Request, evidence);
        if (batching)
        {
            long balance = balances.TryGetValue(owner.UserId, out var prev) ? prev.Balance : Number("SELECT balance FROM users WHERE id=$p0", owner.UserId);
            balances[owner.UserId] = (checked(balance - charge), carry);
            if (charge > 0)
            {
                if (owner.KeyId is long id) budgets[id] = budgets.GetValueOrDefault(id) + charge;
                Run("INSERT INTO ledger(user_id,created,delta,balance,usage_id,reason) VALUES($p0,$p1,$p2,$p3,$p4,'usage')",
                    owner.UserId, now, -charge, balance - charge, usage);
            }
            foreach (var key in new[] { ("hourly", "hour", now / 3600 * 3600), ("daily", "day", now / 86400 * 86400) })
            {
                var v = sums.GetValueOrDefault(key);
                sums[key] = (v.Calls + 1, v.Errors + (status >= 400 ? 1 : 0), v.Input + input, v.Output + output, v.Cost + charge, v.Duration + elapsed);
            }
            return;
        }
        if (charge > 0 && owner.KeyId != null) Run("UPDATE api_keys SET budget=budget-$p0 WHERE id=$p1 AND budget IS NOT NULL", charge, owner.KeyId);
        if (charge > 0) Post(owner.UserId, -charge, usage, "usage");
        Aggregate(now, status, input, output, charge, elapsed);
    }

    void Aggregate(long now, int status, long input, long output, long cost, long duration)
    {
        foreach (var (table, key, seconds) in new[] { ("hourly", "hour", 3600), ("daily", "day", 86400) })
            Run($"""
                INSERT INTO {table} VALUES($p0,1,$p1,$p2,$p3,$p4,$p5)
                ON CONFLICT({key}) DO UPDATE SET requests=requests+1,errors=errors+excluded.errors,
                  input=input+excluded.input,output=output+excluded.output,cost=cost+excluded.cost,duration_ms=duration_ms+excluded.duration_ms
                """, now / seconds * seconds, status >= 400 ? 1 : 0, input, output, cost, duration);
    }

    public Receipt? GetReceipt(long owner, string id) => Read("""
        SELECT request,protocol,state,input,output,cached,written,cost,duration_ms,ttft_ms,retries
        FROM requests r JOIN usage_logs l ON r.usage_id=l.id WHERE r.user_id=$p0 AND request=$p1
        """, r => new Receipt(r.GetString(0), r.GetString(1), r.GetString(2), Optional(r, 3), Optional(r, 4),
            r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), Optional(r, 9), r.GetInt64(10)), owner, id).SingleOrDefault();

    public Pending[] PendingRequests() => Read("""
        SELECT request,user_id,created,reserved,model,channel,state,pricing FROM requests
        WHERE state='pending' OR (state='active' AND created<unixepoch()-2100) ORDER BY created
        """, r => new Pending(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7)));

    public void ResolveCharge(string request, long amount, long actor, Identity? caller = null) => Atomic(() =>
    {
        if (amount is < 0 or > 1000000000000) throw new ArgumentException("Invalid manual amount.");
        if (Run("""
            UPDATE requests SET state=$p0 WHERE request=$p1 AND
            (state='pending' OR (state='active' AND created<unixepoch()-2100))
            """, amount == 0 ? "released" : "settled", request) != 1) throw new ArgumentException("Not pending.");
        long user = Number("SELECT user_id FROM requests WHERE request=$p0", request);
        if (caller != null)
        {
            RequireCurrentRole(caller);
            RequireAccountAccess(caller, user);
        }
        long usage = Number("SELECT coalesce(usage_id,0) FROM requests WHERE request=$p0", request);
        if (usage == 0)
        {
            Run("""
                INSERT INTO usage_logs(created,user_id,key_id,model,channel,status,duration_ms,cost,stream,reference,kind)
                SELECT created,user_id,key_id,model,channel,599,0,0,0,request,protocol FROM requests WHERE request=$p0
                """, request);
            usage = Number("SELECT last_insert_rowid()");
            Run("UPDATE requests SET usage_id=$p0 WHERE request=$p1", usage, request);
            Aggregate(Number("SELECT created FROM usage_logs WHERE id=$p0", usage), 599, 0, 0, 0, 0);
        }
        if (amount > 0)
        {
            long at = Number("SELECT created FROM usage_logs WHERE id=$p0", usage);
            Run("UPDATE usage_logs SET cost=$p0 WHERE id=$p1", amount, usage);
            Run("UPDATE hourly SET cost=cost+$p0 WHERE hour=$p1", amount, at / 3600 * 3600);
            Run("UPDATE daily SET cost=cost+$p0 WHERE day=$p1", amount, at / 86400 * 86400);
            Run("UPDATE api_keys SET budget=budget-$p0 WHERE id=(SELECT key_id FROM requests WHERE request=$p1) AND budget IS NOT NULL", amount, request);
            Post(user, -amount, usage, "manual settlement");
        }
        Run("UPDATE requests SET evidence='manual' WHERE request=$p0", request);
        Audit(actor, "settle:" + request, user);
        return true;
    });
}
