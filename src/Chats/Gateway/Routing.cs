using System.Text.Json;
namespace Chats;

// All rates are micro-units per million tokens, except the flat per-call fee.
record Rates(long? Input = null, long? Output = null, long? Read = null, long? Write = null, long Fee = 0,
    long ExpenseInput = 0, long ExpenseOutput = 0, long ExpenseRead = 0, long ExpenseWrite = 0, long ExpenseFee = 0, long? Hold = null)
{
    public string Serialize()
    {
        long?[] prices = [Input, Output, Read, Write, Fee, ExpenseInput, ExpenseOutput, ExpenseRead, ExpenseWrite, ExpenseFee, Hold];
        if (prices.Any(x => x is < 0 or > 1000000000)) throw new ArgumentException("Price out of range.");
        return JsonSerializer.Serialize(this, Wire.Default.Rates);
    }
    public static Rates? Parse(string? json) => json == null ? null : JsonSerializer.Deserialize(json, Wire.Default.Rates);
}
record Destination(string Channel, string BaseUrl, string Secret, string Upstream, long InputPrice, long OutputPrice,
    long ModelId, long ChannelId, int Priority, int Weight, int Timeout, bool Retry, Rates Price);

sealed partial class Store
{
    const string Routes = """
        FROM models m JOIN channel_models b ON b.model_id=m.id JOIN channels c ON c.id=b.channel_id
        WHERE m.enabled AND c.enabled AND NOT c.maintenance AND (NOT EXISTS(SELECT 1 FROM grants g WHERE g.model_id=m.id)
          OR EXISTS(SELECT 1 FROM grants g WHERE g.model_id=m.id AND g.user_id=$p0))
        """;
    public ModelList Models(long user)
    {
        var rows = Read("SELECT m.name,c.protocols,b.protocols,c.id,b.upstream " + Routes + " ORDER BY m.name", r =>
            (Name: r.GetString(0), Available: Effective(r.GetInt64(3), r.GetString(4), r.GetString(1), r.GetString(2))), user);
        return new(rows.GroupBy(x => x.Name).Select(group => new ModelItem(group.Key,
            group.SelectMany(x => x.Available).Distinct().ToArray()))
            .Where(x => x.Capabilities.Length > 0).ToArray());
    }
    static string Protocols(Change input, bool inherit = false)
    {
        var names = input.CapabilityList ?? Capabilities.Legacy(input.Protocols ?? (inherit ? "" : "chat"));
        if ((names.Length == 0 && !inherit) || names.Any(n => !Capabilities.Names.Contains(n) || !names.Contains(Capabilities.Parent(n))))
            throw new ArgumentException("Invalid protocol or missing parent.");
        return string.Join(',', names.Distinct());
    }
    public Destination[] Resolve(string name, long user, string[] required)
    {
        var routes = Read("""
            SELECT c.name,c.base_url,c.secret,b.upstream,m.input_price,m.output_price,m.id,c.id,b.priority,b.weight,c.timeout,c.retry,
            coalesce(b.rates,m.rates),c.protocols,b.protocols
            """ + " " + Routes + """
             AND m.name=$p1
            """, r =>
        {
            if (required.Except(Effective(r.GetInt64(7), r.GetString(3), r.GetString(13), r.GetString(14))).Any()) return null;
            var price = Rates.Parse(r.IsDBNull(12) ? null : r.GetString(12)) ?? new Rates();
            long input = price.Input ?? r.GetInt64(4), output = price.Output ?? r.GetInt64(5);
            return new Destination(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), input, output,
                r.GetInt64(6), r.GetInt64(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.GetBoolean(11),
                price with { Input = input, Output = output });
        }, user, name).OfType<Destination>();
        return routes.OrderByDescending(x => x.Priority)
            .ThenBy(x => -Math.Log(1 - Random.Shared.NextDouble()) / x.Weight).ToArray();
    }

    static string? Str(Microsoft.Data.Sqlite.SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
    Result Configure(string resource, Change x, Result result)
    {
        switch (resource)
        {
            case "channels":
                if (!string.IsNullOrEmpty(x.HealthPath) && (!x.HealthPath.StartsWith('/') || x.HealthPath.StartsWith("//") || x.HealthPath.Any(c => !(char.IsAsciiLetterOrDigit(c) || "/_-.".Contains(c))))) throw new ArgumentException("Use a local health path.");
                Run("UPDATE channels SET maintenance=$p0,health_url=nullif($p1,'') WHERE id=$p2", x.Maintenance, x.HealthPath, result.Id);
                int timeout = x.Timeout ?? 120;
                if (timeout is < 1 or > 1800) throw new ArgumentException("Timeout out of range.");
                Run("UPDATE channels SET protocols=$p0,timeout=$p1,retry=$p2 WHERE id=$p3", Protocols(x), timeout, x.Retry, result.Id);
                break;
            case "models":
                if (x.Context < 0) throw new ArgumentException("Invalid context.");
                Run("UPDATE models SET rates=$p0,context=$p1,display=$p2 WHERE id=$p3", x.Rates?.Serialize(), x.Context, x.Display, result.Id);
                if (x.Description?.Length > 2000) throw new ArgumentException("Model description exceeds 2000 characters.");
                Run("UPDATE models SET description=nullif(coalesce($p0,description),''),listed=coalesce($p1,listed) WHERE id=$p2",
                    x.Description?.Trim(), x.Listed, result.Id);
                Run("DELETE FROM grants WHERE model_id=$p0", result.Id);
                foreach (var owner in (x.Grants ?? []).Distinct()) Run("INSERT INTO grants VALUES($p0,$p1)", result.Id, owner);
                break;
            case "bindings":
                int weight = x.Weight ?? 1;
                if (weight is < 1 or > 10000) throw new ArgumentException("Invalid weight.");
                string protocols = Protocols(x, true);
                var config = Read("SELECT protocols FROM channels WHERE id=$p0", r => r.GetString(0), x.ChannelId).Single();
                var allowed = Effective(x.ChannelId, Text(x.Upstream), config, "");
                if (protocols != "" && Capabilities.Expand(protocols).Except(allowed).Any()) throw new ArgumentException("Unsupported channel capability.");
                Run("UPDATE channel_models SET weight=$p0,protocols=$p1,rates=$p2 WHERE model_id=$p3 AND channel_id=$p4",
                    weight, protocols, x.Rates?.Serialize(), x.ModelId, x.ChannelId);
                break;
        }
        return result;
    }
}
