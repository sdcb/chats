using System.Text.Json.Nodes;
using DBFile = Chats.DB.File;

namespace Chats.BE.Services.Models.Neutral;

/// <summary>
/// Base class for neutral content that is independent of any third-party SDK or database model.
/// Use pattern matching (is/switch) to check the concrete type.
/// </summary>
public abstract record NeutralContent
{
    /// <summary>
    /// Optional cache control for this content block.
    /// </summary>
    public NeutralCacheControl? CacheControl { get; init; }

    /// <summary>
    /// Returns true if this content represents a file (FileUrl, FileBlob, or FileId).
    /// </summary>
    public bool IsFile => this is NeutralFileUrlContent or NeutralFileBlobContent or NeutralFileContent or NeutralProviderFileContent or NeutralDocumentContent;
}

/// <summary>
/// Text content.
/// </summary>
public record NeutralTextContent : NeutralContent
{
    public required string Content { get; init; }

    public static NeutralTextContent Create(string content, NeutralCacheControl? cacheControl = null)
        => new() { Content = content, CacheControl = cacheControl };
}

/// <summary>
/// File URL content.
/// </summary>
public record NeutralFileUrlContent : NeutralContent
{
    public required string Url { get; init; }

    public static NeutralFileUrlContent Create(string url, NeutralCacheControl? cacheControl = null)
        => new() { Url = url, CacheControl = cacheControl };
}

/// <summary>
/// File blob (binary data) content.
/// </summary>
public record NeutralFileBlobContent : NeutralContent
{
    public required byte[] Data { get; init; }
    public required string MediaType { get; init; }

    public static NeutralFileBlobContent Create(byte[] data, string mediaType, NeutralCacheControl? cacheControl = null)
        => new() { Data = data, MediaType = mediaType, CacheControl = cacheControl };
}

/// <summary>
/// File reference by database object (only for App chat).
/// Will be converted to FileUrl/FileBlob before sending to API.
/// Allows passing file objects directly to avoid repeated database queries.
/// </summary>
public record NeutralFileContent : NeutralContent
{
    public required DBFile File { get; init; }

    public static NeutralFileContent Create(DBFile file)
        => new() { File = file };
}

/// <summary>
/// A file that has already been uploaded to the model provider's Files API and is referenced by its remote file id.
/// Only produced in PreProcess for services that can render provider file references.
/// </summary>
public record NeutralProviderFileContent : NeutralContent
{
    public required string RemoteFileId { get; init; }
    public required string MediaType { get; init; }

    public bool IsImage => MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public static NeutralProviderFileContent Create(string remoteFileId, string mediaType, NeutralCacheControl? cacheControl = null)
        => new() { RemoteFileId = remoteFileId, MediaType = mediaType, CacheControl = cacheControl };
}

/// <summary>
/// Document/file content with filename metadata. Supports inline binary, URL and provider file id sources.
/// </summary>
public record NeutralDocumentContent : NeutralContent
{
    public string? FileName { get; init; }
    public string? MediaType { get; init; }
    public byte[]? Data { get; init; }
    public string? Url { get; init; }
    public string? ProviderFileId { get; init; }

    public bool HasInlineData => Data != null;
    public bool HasUrl => !string.IsNullOrEmpty(Url);
    public bool HasProviderFileId => !string.IsNullOrEmpty(ProviderFileId);

    public static NeutralDocumentContent FromBlob(
        byte[] data,
        string mediaType,
        string? fileName = null,
        NeutralCacheControl? cacheControl = null)
        => new()
        {
            Data = data,
            MediaType = mediaType,
            FileName = fileName,
            CacheControl = cacheControl,
        };

    public static NeutralDocumentContent FromUrl(
        string url,
        string? fileName = null,
        string? mediaType = null,
        NeutralCacheControl? cacheControl = null)
        => new()
        {
            Url = url,
            FileName = fileName,
            MediaType = mediaType,
            CacheControl = cacheControl,
        };

    public static NeutralDocumentContent FromProviderFile(
        string providerFileId,
        string? fileName = null,
        string? mediaType = null,
        NeutralCacheControl? cacheControl = null)
        => new()
        {
            ProviderFileId = providerFileId,
            FileName = fileName,
            MediaType = mediaType,
            CacheControl = cacheControl,
        };

    public static bool TryParseDataUrl(string value, out string mediaType, out byte[] data)
    {
        mediaType = string.Empty;
        data = [];
        if (!value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int commaIndex = value.IndexOf(',');
        if (commaIndex <= 5)
        {
            return false;
        }

        string header = value[5..commaIndex];
        bool isBase64 = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        mediaType = (isBase64 ? header[..^7] : header).Split(';')[0];
        if (string.IsNullOrWhiteSpace(mediaType))
        {
            mediaType = "application/octet-stream";
        }

        string payload = value[(commaIndex + 1)..];
        try
        {
            data = isBase64 ? Convert.FromBase64String(payload) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// Provider-specific raw content block that can only be passed through to the originating provider.
/// </summary>
public record NeutralRawBlockContent : NeutralContent
{
    public required string Type { get; init; }
    public required JsonObject Json { get; init; }

    public static NeutralRawBlockContent Create(string type, JsonObject json, NeutralCacheControl? cacheControl = null)
        => new()
        {
            Type = type,
            Json = json,
            CacheControl = cacheControl,
        };
}

/// <summary>
/// Think/reasoning content (for models with extended thinking).
/// </summary>
public record NeutralThinkContent : NeutralContent
{
    public required string Content { get; init; }
    /// <summary>
    /// Signature for Anthropic/Gemini/Response api thinking blocks (required for multi-step tool call).
    /// </summary>
    public string? Signature { get; init; }

    public static NeutralThinkContent Create(string content, string? signature = null, NeutralCacheControl? cacheControl = null)
        => new() { Content = content, Signature = signature, CacheControl = cacheControl };
}

/// <summary>
/// Tool call content (assistant requesting to use a tool).
/// </summary>
public record NeutralToolCallContent : NeutralContent
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Parameters { get; init; }

    public static NeutralToolCallContent Create(string id, string name, string parameters, NeutralCacheControl? cacheControl = null)
        => new() { Id = id, Name = name, Parameters = parameters, CacheControl = cacheControl };
}

/// <summary>
/// Tool call response content (response from tool execution).
/// </summary>
public record NeutralToolCallResponseContent : NeutralContent
{
    public required string ToolCallId { get; init; }
    public required string Response { get; init; }
    public bool IsSuccess { get; init; } = true;
    public int DurationMs { get; init; } = 0;

    public static NeutralToolCallResponseContent Create(string toolCallId, string response, bool isSuccess = true, int durationMs = 0, NeutralCacheControl? cacheControl = null)
        => new() { ToolCallId = toolCallId, Response = response, IsSuccess = isSuccess, DurationMs = durationMs, CacheControl = cacheControl };
}

/// <summary>
/// Error content.
/// </summary>
public record NeutralErrorContent : NeutralContent
{
    public required string Content { get; init; }

    public static NeutralErrorContent Create(string content, NeutralCacheControl? cacheControl = null)
        => new() { Content = content, CacheControl = cacheControl };
}
