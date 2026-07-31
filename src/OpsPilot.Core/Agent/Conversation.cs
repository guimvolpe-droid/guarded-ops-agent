namespace OpsPilot.Core.Agent;

public static class MessageRoles
{
    public const string System = "system";
    public const string User = "user";
    public const string Assistant = "assistant";
    public const string Tool = "tool";
}

/// <summary>
/// Provider-neutral conversation message. Adapters translate this to their wire format.
/// A "tool" message carries the result of a tool call back to the model.
/// </summary>
public sealed record AgentMessage(
    string Role,
    string? Text = null,
    IReadOnlyList<ToolCallRequest>? ToolCalls = null,
    string? ToolCallId = null);

/// <summary>
/// A tool call as the model produced it. Arguments stay a raw string on purpose:
/// models emit malformed JSON, and the loop must be able to represent and audit that
/// instead of crashing or silently guessing.
/// </summary>
public sealed record ToolCallRequest(string Id, string Name, string RawArgumentsJson);

public sealed record LlmResponse(string? Text, IReadOnlyList<ToolCallRequest> ToolCalls)
{
    public static LlmResponse OfText(string text) => new(text, Array.Empty<ToolCallRequest>());
}
