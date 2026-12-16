namespace OpsPilot.Core.Agent;

public sealed record AgentRunOutcome(
    string RunId,
    string Reply,
    IReadOnlyList<string> PendingActionIds,
    IReadOnlyList<string> ExecutedTools,
    IReadOnlyList<string> DeniedTools,
    int MalformedToolCalls,
    string Status);
