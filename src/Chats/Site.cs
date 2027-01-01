namespace Chats;

sealed record Site(string Brand = "Chats", string Accent = ".NET", string Title = "", string Subtitle = "", string Description = "", string BaseUrl = "", string Content = "", string Footer = "", long Revision = 0, string? IconSvg = null, bool? IconBackground = null,
    string? Currency = null, int? Decimals = null, bool CurrencyLocked = false, bool DecimalsLocked = false)
{
    public static bool ValidSymbol(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 10
        && value == value.Trim() && !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
    public static bool ValidUrl(string? url) => url == "" || (url is { Length: <= 512 } && !url.Any(char.IsWhiteSpace)
        && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.UserInfo == "" && u.Query == "" && u.Fragment == "" && !url.Contains('\\'));
    public void Validate()
    {
        if ((Currency != null && !ValidSymbol(Currency)) || Decimals is < 0 or > 6)
            throw new ArgumentException("Invalid currency symbol or decimal places.");
        if (string.IsNullOrWhiteSpace(Brand) || Brand.Length > 80 || Title is not { Length: <= 120 } || Subtitle is not { Length: <= 120 }
            || Description is not { Length: <= 500 } || Content is not { Length: <= 50000 } || Footer is not { Length: <= 240 }
            || (Accent is not (".NET" or "Azure" or "Emerald" or "Amber" or "Rose" or "Pink" or "Cyan") && !(Accent is { Length: 7 } && Accent[0] == '#' && Accent.Skip(1).All(char.IsAsciiHexDigit))) || !ValidUrl(BaseUrl))
            throw new ArgumentException("Invalid site fields or public HTTP(S) base URL.");
    }
}
