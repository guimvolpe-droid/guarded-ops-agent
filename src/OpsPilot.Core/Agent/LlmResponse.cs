namespace OpsPilot.Core.Agent;

public sealed record LlmResponse(string? Text, IReadOnlyList<ToolCallRequest> ToolCalls)
{
    public static LlmResponse OfText(string text) => new(text, Array.Empty<ToolCallRequest>());
}
