namespace Chats;

static class RuntimeOptions
{
    public static string MissingUsage = "pending";
    public static string? Currency;
    public static int? Decimals;
    public static void Configure(IConfiguration config)
    {
        MissingUsage = config["missingUsage"] ?? "pending";
        Currency = config["currency:symbol"];
        Decimals = config["currency:decimals"] is string text ? int.Parse(text) : null;
        if (MissingUsage is not ("pending" or "release") || (Currency != null && !Site.ValidSymbol(Currency)) || Decimals is < 0 or > 6)
            throw new ArgumentException("Invalid missingUsage or currency configuration.");
    }
}
