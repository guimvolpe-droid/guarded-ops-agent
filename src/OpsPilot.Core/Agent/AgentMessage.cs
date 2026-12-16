namespace OpsPilot.Core.Agent;

/// <summary>
/// Provider-neutral conversation message. Adapters translate this to their wire format.
/// A "tool" message carries the result of a tool call back to the model.
/// </summary>
public sealed record AgentMessage(
    string Role,
    string? Text = null,
    IReadOnlyList<ToolCallRequest>? ToolCalls = null,
    string? ToolCallId = null);
