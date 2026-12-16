using OpsPilot.Core.Agent;
using OpsPilot.Core.Tools;

namespace OpsPilot.Core.Ports;

/// <summary>The LLM behind the loop. Default implementation replays recorded fixtures offline.</summary>
public interface ILlmAdapter
{
    Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default);
}
