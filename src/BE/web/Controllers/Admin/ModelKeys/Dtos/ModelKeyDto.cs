using Chats.BE.Services.Common;
using System.Text.Json.Serialization;

namespace Chats.BE.Controllers.Admin.ModelKeys.Dtos;

public record ModelKeyDto
{
    [JsonPropertyName("id")]
    public required short Id { get; init; }

    [JsonPropertyName("modelProviderId")]
    public required short ModelProviderId { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("enabledModelCount")]
    public required int EnabledModelCount { get; init; }

    [JsonPropertyName("totalModelCount")]
    public required int TotalModelCount { get; init; }

    [JsonPropertyName("host")]
    public required string? Host { get; init; }

    [JsonPropertyName("secret")]
    public required string? Secret { get; init; }

    [JsonPropertyName("customHeaders")]
    public required string? CustomHeaders { get; init; }

    [JsonPropertyName("customBody")]
    public required string? CustomBody { get; init; }

    [JsonPropertyName("supportsFilesApi")]
    public required bool SupportsFilesApi { get; init; }

    [JsonPropertyName("createdAt")]
    public required DateTime CreatedAt { get; init; }

    public ModelKeyDto WithMaskedKeys()
    {
        return this with { Secret = Secret.JsonToMaskedNull() };
    }
}
