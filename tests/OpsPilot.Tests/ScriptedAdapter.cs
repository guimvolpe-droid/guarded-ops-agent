using OpsPilot.Core.Agent;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Tests;

/// <summary>An ILlmAdapter scripted inline by a test. Returns the queued responses in order, then a plain text reply.</summary>
public sealed class ScriptedAdapter : ILlmAdapter
{
    private readonly Queue<LlmResponse> _responses;

    public ScriptedAdapter(params LlmResponse[] responses) => _responses = new(responses);

    public List<IReadOnlyList<AgentMessage>> SeenConversations { get; } = new();

    public Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default)
    {
        SeenConversations.Add(conversation.ToList());
        if (_responses.Count == 0)
            return Task.FromResult(LlmResponse.OfText("Script exhausted."));
        return Task.FromResult(_responses.Dequeue());
    }
}
