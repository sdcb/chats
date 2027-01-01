using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Chats;

// Only static vector shapes and local paint servers. Never serve the submitted XML directly.
sealed class SiteIcon
{
    const int Limit = 64 * 1024;
    static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "path", "circle", "ellipse", "rect", "line", "polygon", "polyline",
        "defs", "linearGradient", "radialGradient", "stop", "title", "desc"
    };
    static readonly HashSet<string> Attributes = new(StringComparer.Ordinal)
    {
        "viewBox", "preserveAspectRatio", "id", "version", "width", "height", "x", "y", "x1", "y1", "x2", "y2",
        "cx", "cy", "rx", "ry", "r", "d", "points", "transform", "opacity", "fill", "fill-rule", "fill-opacity",
        "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit",
        "stroke-dasharray", "stroke-dashoffset", "color", "clip-rule", "vector-effect", "gradientUnits",
        "gradientTransform", "spreadMethod", "fx", "fy", "fr", "offset", "stop-color", "stop-opacity"
    };

    static bool Paint(string value)
    {
        if (value.StartsWith("url(#", StringComparison.Ordinal) && value.EndsWith(')') && value.Length > 6)
            return value[5..^1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        if (value.StartsWith('#')) return value.Length is 4 or 5 or 7 or 9 && value.Skip(1).All(char.IsAsciiHexDigit);
        if (value.All(char.IsAsciiLetter)) return true;
        int split = value.IndexOf('(');
        return split > 0 && value[..split] is "rgb" or "rgba" or "hsl" or "hsla" && value.EndsWith(')')
            && value[(split + 1)..^1].All(c => char.IsAsciiDigit(c) || c is ' ' or ',' or '.' or '%' or '-' or '/');
    }

    static XElement Read(string input)
    {
        if (Encoding.UTF8.GetByteCount(input) > Limit) throw new ArgumentException("SVG exceeds 64 KiB.");
        try
        {
            using var reader = XmlReader.Create(new StringReader(input.Trim()), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit,
                IgnoreComments = true, IgnoreWhitespace = true
            });
            var document = XDocument.Load(reader);
            var root = document.Root!;
            if (root.Name.LocalName != "svg" || (root.Name.Namespace != Svg && root.Name.Namespace != XNamespace.None)
                || document.DescendantNodes().Any(n => n is XProcessingInstruction))
                throw new ArgumentException("Expected a standalone SVG.");
            var ns = root.Name.Namespace;
            int count = 0;
            foreach (var element in root.DescendantsAndSelf())
            {
                if (++count > 2048 || element.Ancestors().Take(33).Count() > 32)
                    throw new ArgumentException("SVG is too complex.");
                if (element.Name.Namespace != ns || !Elements.Contains(element.Name.LocalName) ||
                    (element != root && element.Name.LocalName == "svg"))
                    throw new ArgumentException("Use static SVG shapes and gradients only.");
                foreach (var a in element.Attributes().ToArray())
                {
                    if (a.IsNamespaceDeclaration) { a.Remove(); continue; }
                    if (a.Name.Namespace != XNamespace.None || !Attributes.Contains(a.Name.LocalName))
                        throw new ArgumentException("Unsupported SVG attribute. Use presentation attributes instead of styles or links.");
                    if (a.Name.LocalName is "fill" or "stroke" or "color" or "stop-color" && !Paint(a.Value.Trim()))
                        throw new ArgumentException("Use solid colors or local SVG gradients.");
                }
                element.Name = Svg + element.Name.LocalName;
            }
            if (root.Attribute("viewBox") == null && root.Attribute("width") is { } w && root.Attribute("height") is { } h)
                root.SetAttributeValue("viewBox", $"0 0 {w.Value.TrimEnd('p','x')} {h.Value.TrimEnd('p','x')}");
            var parts = ((string?)root.Attribute("viewBox") ?? "").Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4 || parts.Where((v, i) => !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                || !double.IsFinite(n) || (i >= 2 && n <= 0)).Any())
                throw new ArgumentException("SVG needs a valid viewBox or positive width and height.");
            root.SetAttributeValue("viewBox", string.Join(' ', parts));
            return root;
        }
        catch (XmlException) { throw new ArgumentException("Invalid SVG XML. DTDs are not allowed."); }
    }

    static string Accent(string value) => value switch
    {
        "Azure" => "#155db6", "Emerald" => "#067351", "Amber" => "#985300", "Rose" => "#b92453",
        "Pink" => "#a72987", "Cyan" => "#036b83",
        _ when value.Length == 7 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit) => value,
        _ => "#5841ca"
    };

    public static byte[] Render(Site site)
    {
        string color = Accent(site.Accent);
        if (string.IsNullOrEmpty(site.IconSvg))
            return Encoding.UTF8.GetBytes($"""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 40"><rect width="40" height="40" rx="12" fill="{color}"/><path d="M11 10h13a6 6 0 016 6v5a6 6 0 01-6 6h-5l-7 5v-5a5 5 0 01-4-5v-6q0-4 3-6" fill="white"/><path d="M14 16h10m-10 5h6" stroke="{color}" stroke-width="2.4" stroke-linecap="round"/></svg>
                """);
        var art = Read(site.IconSvg);
        bool pad = site.IconBackground == true;
        var root = new XElement(Svg + "svg", new XAttribute("viewBox", "0 0 100 100"));
        if (pad) root.Add(new XElement(Svg + "rect", new XAttribute("width", 100), new XAttribute("height", 100),
            new XAttribute("rx", 26), new XAttribute("fill", color)));
        foreach (string axis in new[] { "x", "y" }) art.SetAttributeValue(axis, pad ? 14 : 0);
        foreach (string dim in new[] { "width", "height" }) art.SetAttributeValue(dim, pad ? 72 : 100);
        art.SetAttributeValue("preserveAspectRatio", "xMidYMid meet");
        root.Add(art);
        return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }

    sealed record Image(long Revision, byte[] Bytes, string Tag);
    public static void Map(WebApplication app, Func<Site> current)
    {
        Image? cached = null;
        var sync = new Lock();
        app.MapGet("/api/site/icon.svg", new RequestDelegate(async ctx =>
        {
            Image image;
            lock (sync)
            {
                var site = current();
                if (cached?.Revision != site.Revision)
                {
                    var bytes = Render(site);
                    cached = new(site.Revision, bytes, '"' + Convert.ToHexStringLower(SHA256.HashData(bytes)) + '"');
                }
                image = cached;
            }
            ctx.Response.Headers.CacheControl = "public, no-cache";
            ctx.Response.Headers.ETag = image.Tag;
            if (ctx.Request.GetTypedHeaders().IfNoneMatch?.Any(t => t.Tag == image.Tag || t.Tag == "*") == true)
            {
                ctx.Response.StatusCode = 304;
                return;
            }
            await Send(ctx, image.Bytes);
        }));
        app.MapGet("/api/site/editor", new RequestDelegate(async ctx =>
        {
            if (!Access.Current(ctx)!.Admin) throw new UnauthorizedAccessException();
            await ctx.Response.WriteAsJsonAsync(current(), Wire.Default.Site);
        }));
        app.MapPost("/api/site/icon-preview", new RequestDelegate(async ctx =>
        {
            if (!Access.Current(ctx)!.Admin) throw new UnauthorizedAccessException();
            if (!ctx.Request.HasJsonContentType()) throw new ArgumentException("Expected JSON.");
            var draft = await ctx.Request.ReadFromJsonAsync(Wire.Default.Site, ctx.RequestAborted) ?? throw new ArgumentException("Missing icon.");
            draft.Validate();
            await Send(ctx, Render(draft));
        }));
    }

    static Task Send(HttpContext ctx, byte[] bytes)
    {
        ctx.Response.ContentType = "image/svg+xml";
        ctx.Response.Headers.ContentSecurityPolicy = "default-src 'none'; base-uri 'none'; frame-ancestors 'none'; sandbox";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.ContentLength = bytes.Length;
        return ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted).AsTask();
    }
}
