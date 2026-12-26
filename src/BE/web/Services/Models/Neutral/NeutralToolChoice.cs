namespace Chats.BE.Services.Models.Neutral;

public enum NeutralToolChoiceMode
{
    Auto,
    None,
    Required,
    Specific,
}

public sealed record NeutralToolChoice
{
    public required NeutralToolChoiceMode Mode { get; init; }
    public string? ToolName { get; init; }
    public IReadOnlyList<string>? AllowedToolNames { get; init; }

    public static NeutralToolChoice Auto() => new() { Mode = NeutralToolChoiceMode.Auto };
    public static NeutralToolChoice None() => new() { Mode = NeutralToolChoiceMode.None };
    public static NeutralToolChoice Required() => new() { Mode = NeutralToolChoiceMode.Required };
    public static NeutralToolChoice Specific(string toolName) => new() { Mode = NeutralToolChoiceMode.Specific, ToolName = toolName };
}
