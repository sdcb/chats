namespace Chats;

static class RuntimeOptions
{
    public static string MissingUsage = "pending", Currency = "$";
    public static int Decimals = 6;
    public static void Configure(IConfiguration config)
    {
        MissingUsage = config["missingUsage"] ?? "pending";
        Currency = config["currency:symbol"] ?? "$";
        Decimals = int.Parse(config["currency:decimals"] ?? "6");
        if (MissingUsage is not ("pending" or "release") || Currency.Length is < 1 or > 10 || Decimals is < 0 or > 6)
            throw new ArgumentException("Invalid missingUsage or currency configuration.");
    }
}
