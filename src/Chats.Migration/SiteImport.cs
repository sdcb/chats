using Chats;
using HtmlAgilityPack;
using System.Net;
using System.Text.RegularExpressions;
using System.Data.Common;

static class SiteImport
{
    public static Site Read(DbConnection source, DbTransaction tx, List<string> warnings)
    {
        using var cmd = source.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT key,value FROM options WHERE key IN ('SystemName','ServerAddress','HomePageContent','Footer','general_setting.quota_display_type','general_setting.custom_currency_symbol')";
        using var reader = cmd.ExecuteReader();
        Dictionary<string, string> values = new();
        while (reader.Read()) if (!reader.IsDBNull(1)) values[reader.GetString(0)] = reader.GetString(1).Trim();
        string Get(string key) => values.GetValueOrDefault(key, "");
        string Fit(string text, int max)
        {
            if (text.Length <= max) return text;
            warnings.Add("Review truncated site text.");
            return text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
        }
        string brand = Get("SystemName"), url = Get("ServerAddress"), body = Get("HomePageContent"), title = "", sub = "", description = "";
        if (!Site.ValidUrl(url)) { warnings.Add("Skipped invalid public URL."); url = ""; }
        static string Plain(HtmlNode n) => Regex.Replace(WebUtility.HtmlDecode(n.InnerText), @"\s+", " ").Trim();
        static HtmlNode Parse(string html)
        {
            var doc = new HtmlDocument { OptionMaxNestedChildNodes = 100 };
            doc.LoadHtml(html);
            var root = doc.DocumentNode;
            foreach (var n in root.Descendants().Where(n => n.Name is "script" or "style" or "iframe" or "svg" or "button" or "form" or "noscript" or "template" || n.NodeType == HtmlNodeType.Comment).ToArray()) n.Remove();
            return root;
        }
        if (Regex.IsMatch(body, @"<\s*[a-zA-Z][a-zA-Z0-9]*[\s/>]"))
        {
            warnings.Add("Review converted public homepage. HTML layout and interactive elements are omitted.");
            var root = Parse(body);
            if (root.SelectSingleNode("//h1") is { } heading)
            {
                foreach (var br in heading.Descendants("br").ToArray()) br.ParentNode.ReplaceChild(heading.OwnerDocument.CreateTextNode("|"), br);
                var parts = Plain(heading).Split('|', 2, StringSplitOptions.TrimEntries);
                title = parts[0]; sub = parts.ElementAtOrDefault(1) ?? "";
                var intro = heading.SelectSingleNode("following::p[1]");
                if (intro != null && intro.SelectSingleNode("preceding::*[self::h2 or self::h3]") == null) { description = Plain(intro); intro.Remove(); }
                heading.Remove();
            }
            string Render(HtmlNode n)
            {
                if (n.NodeType == HtmlNodeType.Text) return Regex.Replace(WebUtility.HtmlDecode(n.InnerText), @"\s+", " ");
                var inner = string.Concat(n.ChildNodes.Select(Render));
                var text = inner.Trim();
                if (n.Name == "br") return "\n";
                if (text == "") return "";
                if (n.Name == "a" && Uri.TryCreate(WebUtility.HtmlDecode(n.GetAttributeValue("href", "")), UriKind.Absolute, out var target) && target.Scheme is "http" or "https" && target.UserInfo == "")
                    return $"[{text}](<{target.AbsoluteUri}>)";
                return n.Name switch
                {
                    "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => "\n\n## " + text + "\n\n",
                    "p" or "div" or "section" or "ul" or "ol" or "tr" => "\n\n" + text + "\n\n",
                    "li" => "\n- " + text + "\n",
                    "td" or "th" => text + "  ",
                    "strong" or "b" => "**" + text + "**",
                    "code" => "\x60" + text + "\x60",
                    _ => inner
                };
            }
            body = Regex.Replace(Render(root), @"\n[ \t]*(\n[ \t]*)+", "\n\n").Trim();
            // Some dashboards put a decorative icon in a separate block before the heading.
            body = Regex.Replace(body, @"(?m)^([^\p{L}\p{N}\s#*]{1,6})\n\n## ", "## $1 ");
        }
        var mode = Get("general_setting.quota_display_type").ToUpperInvariant();
        var custom = Get("general_setting.custom_currency_symbol");
        var symbol = mode switch
        {
            "" or "USD" => "$",
            "CNY" => "¥",
            "CUSTOM" when Site.ValidSymbol(custom) => custom,
            _ => "¤"
        };
        if (mode is not ("" or "USD"))
            warnings.Add("Imported a display symbol only. Exchange rates and token display are not applied.");
        if (mode == "CUSTOM" && !Site.ValidSymbol(custom))
            warnings.Add("Missing or invalid currency symbol. Using ¤.");
        var site = new Site(string.IsNullOrWhiteSpace(brand) ? "Chats" : Fit(brand, 80), Title: Fit(title, 120), Subtitle: Fit(sub, 120), Description: Fit(description, 500), BaseUrl: url.TrimEnd('/'), Content: Fit(body, 50000), Footer: Fit(Plain(Parse(Get("Footer"))), 240), Currency: symbol);
        site.Validate();
        return site;
    }
}
