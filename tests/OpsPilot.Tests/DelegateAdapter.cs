using OpsPilot.Core.Agent;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Tests;

/// <summary>An ILlmAdapter whose answer is computed by the test, so it can throw or inspect state mid-run.</summary>
public sealed class DelegateAdapter : ILlmAdapter
{
    private readonly Func<IReadOnlyList<AgentMessage>, Task<LlmResponse>> _complete;

    public DelegateAdapter(Func<IReadOnlyList<AgentMessage>, Task<LlmResponse>> complete) => _complete = complete;

    public Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default) => _complete(conversation);
}
