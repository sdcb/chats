using System.Globalization;
using System.Text.Json;

record Price(long Input, long Output, long Read, long Write, long Fee = 0);

sealed class Pricing
{
    readonly Dictionary<string, Dictionary<string, decimal>> maps = new();
    readonly Dictionary<string, Dictionary<string, string>> billing = new();
    public long Scale { get; }
    public Pricing(Dictionary<string, string> settings, List<string> warnings)
    {
        Scale = 500000;
        if (settings.TryGetValue("QuotaPerUnit", out var text))
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal scale) ||
                scale <= 0 || scale > long.MaxValue || decimal.Truncate(scale) != scale)
                throw new ImportError("Invalid QuotaPerUnit in source settings.");
            Scale = (long)scale;
        }
        else warnings.Add("Using New API's default of 500000 quota units per billing unit.");
        foreach (var (key, raw) in settings)
        {
            if (key == "QuotaPerUnit") continue;
            try
            {
                if (key.StartsWith("billing_setting."))
                {
                    billing[key] = JsonSerializer.Deserialize(raw, MigrationJson.Default.DictionaryStringString) ?? throw new JsonException();
                    continue;
                }
                maps[key] = JsonSerializer.Deserialize(raw, MigrationJson.Default.DictionaryStringDecimal) ?? throw new JsonException();
            }
            catch (JsonException)
            {
                warnings.Add($"Cannot read {key}. Review prices before enabling models.");
                maps[key] = [];
                invalid = true;
            }
        }
    }

    readonly bool invalid;
    public long Money(long quota)
    {
        decimal amount = (decimal)quota * 1000000 / Scale;
        if (decimal.Truncate(amount) != amount) throw new ImportError("Balance cannot be represented exactly in micro-units.");
        return checked((long)amount);
    }

    // Only translate a single unconditional linear tier, never execute source expressions.
    public static Price? Tier(string expression, decimal group)
    {
        var text = expression.Trim();
        if (!text.StartsWith("tier(\"") || !text.EndsWith(')')) return null;
        int end = text.IndexOf('"', 6);
        if (end < 6 || !text[(end + 1)..].TrimStart().StartsWith(',')) return null;
        var rates = new Dictionary<string, long>();
        foreach (var term in text[(end + 1)..^1].TrimStart()[1..].Split('+'))
        {
            var pair = term.Split('*', StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[0] is not ("p" or "c" or "cr" or "cc") ||
                !decimal.TryParse(pair[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
            var micros = value * group * 1000000m;
            if (micros < 0 || micros > 1000000000 || decimal.Truncate(micros) != micros || !rates.TryAdd(pair[0], (long)micros)) return null;
        }
        if (!rates.TryGetValue("p", out var input) || input <= 0 || !rates.TryGetValue("c", out var output)) return null;
        return new(input, output, rates.GetValueOrDefault("cr", input), rates.GetValueOrDefault("cc", input));
    }

    public Price? For(string name)
    {
        if (invalid) return null;
        decimal group = maps.GetValueOrDefault("GroupRatio")?.GetValueOrDefault("default", 1m) ?? 1m;
        if (group <= 0) return null;
        // New API ratios are quota units per token. Chats stores micro-units per million tokens.
        static long Amount(decimal amount)
        {
            if (amount is < 0 or > 1000000000 || amount != decimal.Truncate(amount)) throw new OverflowException();
            return (long)amount;
        }
        try
        {
            if (billing.GetValueOrDefault("billing_setting.billing_mode")?.GetValueOrDefault(name) is string mode && mode != "ratio")
                return mode == "tiered_expr" && billing.GetValueOrDefault("billing_setting.billing_expr")?.GetValueOrDefault(name) is string expression ? Tier(expression, group) : null;
            if (maps.TryGetValue("ModelPrice", out var flat) && flat.TryGetValue(name, out decimal fee) && fee >= 0)
                return fee == 0 ? null : new(0, 0, 0, 0, Amount(fee * group * 1000000));
            if (!maps.TryGetValue("ModelRatio", out var models) || !models.TryGetValue(name, out var ratio) || ratio <= 0 ||
                !maps.TryGetValue("CompletionRatio", out var outputs) || !outputs.TryGetValue(name, out var output) ||
                !maps.TryGetValue("CacheRatio", out var reads) || !maps.TryGetValue("CreateCacheRatio", out var writes))
                return null;
            decimal input = ratio * group * 1000000000000m / Scale;
            return new(Amount(input), Amount(input * output), Amount(input * reads.GetValueOrDefault(name, 1m)),
                Amount(input * writes.GetValueOrDefault(name, 1.25m)));
        }
        catch (OverflowException) { return null; }
    }
}
