using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chats;

readonly record struct Digest(ulong A, ulong B, ulong C, ulong D)
{
    public static Digest Of(string s)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(s), hash);
        return MemoryMarshal.Read<Digest>(hash);
    }
}

sealed class Wallet(string name, long balance, bool unlimited, long carry, bool enabled)
{
    public readonly string Name = name;
    public readonly bool Unlimited = unlimited, Enabled = enabled;
    public long Balance = balance, Reserved, Carry = carry;
}

sealed class Credential(long id, long user, long? expires, long? budget, string[]? models, bool imported)
{
    public readonly long Id = id, User = user;
    public readonly bool Imported = imported;
    public long? Budget = budget;
    public long Reserved;
    public bool Valid => !expires.HasValue || expires.Value > Store.Now;
    public bool Allows(string model) => Valid && (models == null || models.Contains(model));
}

record Choice(Destination Route, string[] Capabilities, List<string> Unverified);
record Catalog(FrozenDictionary<string, Choice[]> Routes, FrozenDictionary<long, HashSet<long>> Grants,
    FrozenDictionary<long, Wallet> Users, FrozenDictionary<Digest, Credential> Keys,
    FrozenDictionary<long, Credential> ById, Policy[] Policies, Pool[] Pools, Product[] Published)
{
    public Identity? Authenticate(string input)
    {
        if (input.Length is 0 or > 1024) return null;
        if (!Keys.TryGetValue(Digest.Of(input), out var key) &&
            (input.StartsWith("sk-", StringComparison.Ordinal) || !Keys.TryGetValue(Digest.Of("sk-" + input), out key) || !key.Imported))
            return null;
        if (!key.Valid || !Users.TryGetValue(key.User, out var account) || !account.Enabled) return null;
        return new(key.User, key.Id, account.Unlimited || Volatile.Read(ref account.Balance) > 0, false, account.Name);
    }

    public IEnumerable<Destination> Match(Identity owner, string model, string[] required)
    {
        if (!Users.TryGetValue(owner.UserId, out var user) || !user.Enabled || !Routes.TryGetValue(model, out var routes)) yield break;
        if (owner.KeyId is long id && (!ById.TryGetValue(id, out var key) || key.User != owner.UserId || !key.Allows(model))) yield break;
        bool verified = false;
        foreach (var c in routes)
            if ((!Grants.TryGetValue(c.Route.ModelId, out var grant) || grant.Contains(owner.UserId)) &&
                required.All(c.Capabilities.Contains))
            {
                verified = true;
                yield return c.Route;
            }
        if (verified || !required.Any(Chats.Capabilities.IsSearch)) yield break;
        foreach (var c in routes)
            if ((!Grants.TryGetValue(c.Route.ModelId, out var grant) || grant.Contains(owner.UserId)) &&
                required.All(id => c.Capabilities.Contains(id) || c.Unverified.Contains(id))) yield return c.Route;
    }
}

sealed partial class Store
{
    public Catalog LoadCatalog() => Atomic(() =>
    {
        var users = Read("SELECT id,name,balance,unlimited,remainder,enabled FROM users",
            r => (Id: r.GetInt64(0), User: new Wallet(r.GetString(1), r.GetInt64(2), r.GetBoolean(3), r.GetInt64(4), r.GetBoolean(5))))
            .ToFrozenDictionary(x => x.Id, x => x.User);
        var keys = Read("SELECT digest,id,user_id,expires,budget,models,imported FROM api_keys WHERE enabled AND deleted IS NULL",
            r => (Hash: MemoryMarshal.Read<Digest>(Convert.FromHexString(r.GetString(0))),
                Key: new Credential(r.GetInt64(1), r.GetInt64(2), Optional(r, 3), Optional(r, 4),
                    r.IsDBNull(5) ? null : JsonSerializer.Deserialize(r.GetString(5), Wire.Default.StringArray), r.GetBoolean(6))))
            .ToFrozenDictionary(x => x.Hash, x => x.Key);
        var byId = keys.Values.ToFrozenDictionary(k => k.Id);
        foreach (var h in Read("SELECT user_id,key_id,reserved FROM requests WHERE state IN ('active','pending')",
                     r => (User: r.GetInt64(0), Key: Optional(r, 1), Amount: r.GetInt64(2))))
        {
            if (users.TryGetValue(h.User, out var u)) u.Reserved += h.Amount;
            if (h.Key is long id && byId.TryGetValue(id, out var k)) k.Reserved += h.Amount;
        }
        var grants = Read("SELECT model_id,user_id FROM grants", r => (Model: r.GetInt64(0), User: r.GetInt64(1)))
            .GroupBy(x => x.Model).ToFrozenDictionary(g => g.Key, g => g.Select(x => x.User).ToHashSet());
        var routes = Read("""
            SELECT c.name,c.base_url,c.secret,b.upstream,m.input_price,m.output_price,m.id,c.id,b.priority,b.weight,c.timeout,c.retry,
            coalesce(b.rates,m.rates),c.protocols,b.protocols,m.name
            FROM models m JOIN channel_models b ON b.model_id=m.id JOIN channels c ON c.id=b.channel_id
            WHERE m.enabled AND c.enabled
            """, r =>
        {
            var p = Rates.Parse(Str(r, 12)) ?? new Rates();
            long input = p.Input ?? r.GetInt64(4), output = p.Output ?? r.GetInt64(5);
            var route = new Destination(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), input, output,
                r.GetInt64(6), r.GetInt64(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10), r.GetBoolean(11),
                p with { Input = input, Output = output });
            List<string> unverified = [];
            return (Model: r.GetString(15), Item: new Choice(route, Effective(route.ChannelId, route.Upstream, r.GetString(13), r.GetString(14), unverified), unverified));
        }).GroupBy(x => x.Model).ToFrozenDictionary(g => g.Key, g => g.Select(x => x.Item).ToArray(), StringComparer.Ordinal);
        var published = Read("""
            SELECT name,display,context,description FROM models m
            WHERE enabled AND coalesce(listed, NOT EXISTS(SELECT 1 FROM grants WHERE model_id=m.id))
            ORDER BY name COLLATE NOCASE
            """, r => (Name: r.GetString(0), Display: Str(r, 1), Context: r.GetInt32(2), Description: Str(r, 3)))
            .Select(m =>
            {
                var choices = routes.GetValueOrDefault(m.Name, []).Where(c => c.Capabilities.Length > 0).ToArray();
                return new Product(m.Name, m.Display, m.Context, choices.SelectMany(c => c.Capabilities).Distinct().ToArray(),
                    choices.Select(c => PublicRates(c.Route.Price)!).Distinct().ToArray(), m.Description);
            }).Where(m => m.Capabilities.Length > 0).ToArray();
        return new Catalog(routes, grants, users, keys, byId, Policies(), Pools(), published);
    });
}
