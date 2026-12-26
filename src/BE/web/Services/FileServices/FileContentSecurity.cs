using Microsoft.Net.Http.Headers;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Chats.BE.Services.FileServices;

public sealed record FileDeliveryPolicy(string ContentType, bool Inline);

/// <summary>
/// Central policy for how user-uploaded files are stored and served.
/// Active content (HTML, SVG, XML, JavaScript, ...) must never be served inline on the application origin.
/// </summary>
public static class FileContentSecurity
{
    public const string DefaultContentType = "application/octet-stream";
    public const string NoSniffHeaderName = "X-Content-Type-Options";
    public const string NoSniffHeaderValue = "nosniff";
    public const string ContentSecurityPolicyHeaderName = "Content-Security-Policy";
    public const string ContentSecurityPolicyHeaderValue = "sandbox; default-src 'none'";

    private static readonly HashSet<string> SafeInlineMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/gif",
        "image/webp",
        "image/avif",
        "image/bmp",
        "text/plain",
        "audio/mpeg",
        "audio/mp4",
        "audio/ogg",
        "audio/wav",
        "audio/webm",
        "audio/aac",
        "audio/flac",
        "video/mp4",
        "video/webm",
        "video/ogg",
        "video/quicktime",
        "application/pdf",
    };

    /// <summary>
    /// Normalizes the client-declared Content-Type before storing it: drops unknown/active types to
    /// application/octet-stream and prefers magic-byte detected types for known binary formats.
    /// </summary>
    public static string NormalizeUploadMediaType(string? declaredMediaType, ReadOnlySpan<byte> content)
    {
        string? declared = ParseMediaType(declaredMediaType);
        if (TryDetectKnownMediaType(content, out string? detected))
        {
            return detected;
        }

        if (declared != null && SafeInlineMediaTypes.Contains(declared))
        {
            return declared;
        }

        return DefaultContentType;
    }

    public static bool IsSafeInlineMediaType(string? mediaType)
    {
        string? normalized = ParseMediaType(mediaType);
        return normalized != null && SafeInlineMediaTypes.Contains(normalized);
    }

    /// <summary>
    /// Resolves the response Content-Type and disposition for a stored file. Existing rows with
    /// unsafe stored media types (e.g. text/html uploaded before this policy existed) are served as attachments.
    /// </summary>
    public static FileDeliveryPolicy ResolveDeliveryPolicy(string? storedMediaType)
    {
        string? normalized = ParseMediaType(storedMediaType);
        if (normalized != null && SafeInlineMediaTypes.Contains(normalized))
        {
            return new FileDeliveryPolicy(normalized, Inline: true);
        }

        return new FileDeliveryPolicy(DefaultContentType, Inline: false);
    }

    public static string? ParseMediaType(string? mediaType)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            return null;
        }

        if (!MediaTypeHeaderValue.TryParse(mediaType, out MediaTypeHeaderValue? parsed))
        {
            return null;
        }

        string? normalized = parsed.MediaType.Value?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    private static bool TryDetectKnownMediaType(ReadOnlySpan<byte> content, [NotNullWhen(true)] out string? mediaType)
    {
        if (content.Length >= 8
            && content[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            mediaType = "image/png";
            return true;
        }

        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
        {
            mediaType = "image/jpeg";
            return true;
        }

        if (content.Length >= 6
            && (content[..6].SequenceEqual("GIF87a"u8) || content[..6].SequenceEqual("GIF89a"u8)))
        {
            mediaType = "image/gif";
            return true;
        }

        if (content.Length >= 12
            && content[..4].SequenceEqual("RIFF"u8)
            && content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            mediaType = "image/webp";
            return true;
        }

        if (content.Length >= 2 && content[0] == (byte)'B' && content[1] == (byte)'M')
        {
            mediaType = "image/bmp";
            return true;
        }

        if (content.Length >= 12 && content.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            ReadOnlySpan<byte> brand = content.Slice(8, 4);
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
            {
                mediaType = "image/avif";
                return true;
            }
        }

        if (content.Length >= 5 && content[..5].SequenceEqual("%PDF-"u8))
        {
            mediaType = "application/pdf";
            return true;
        }

        mediaType = null;
        return false;
    }
}
