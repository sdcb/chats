namespace Chats.BE.Services.Configs;

public static class DBConfigKey
{
    public const string TencentSms = "tencentSms";

    public const string SiteInfo = "siteInfo";

    public const string ChatTitleSummary = "chatTitleSummary";

    public const string InboundRequestTrace = "inboundRequestTrace";

    public const string OutboundRequestTrace = "outboundRequestTrace";

    /// <summary>Auto-generated key for URL/ID encryption and file link signing. Managed by the database, not editable via admin API.</summary>
    public const string UrlEncryptionKey = "system.urlEncryptionKey";

    /// <summary>Auto-generated JWT signing key. Managed by the database, not editable via admin API.</summary>
    public const string JwtSecretKey = "system.jwtSecretKey";

    public static bool IsReserved(string? key)
    {
        return key != null
            && (string.Equals(key, UrlEncryptionKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, JwtSecretKey, StringComparison.OrdinalIgnoreCase));
    }
}
