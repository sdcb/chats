using Chats.BE.Controllers.Chats.Models.Dtos;
using System.Text.Json.Serialization;

namespace Chats.BE.Controllers.Admin.AdminModels.Dtos;

public record AdminModelDto : ModelDto
{
    [JsonPropertyName("overrideUrl")]
    public required string? OverrideUrl { get; init; }

    [JsonPropertyName("customHeaders")]
    public required string? CustomHeaders { get; init; }

    [JsonPropertyName("customBody")]
    public required string? CustomBody { get; init; }
}
