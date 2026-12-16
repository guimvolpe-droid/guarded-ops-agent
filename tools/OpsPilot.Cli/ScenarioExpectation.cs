namespace OpsPilot.Cli;

public sealed record ScenarioExpectation(
    List<string>? ExecutedTools,
    int? PendingCount,
    List<string>? PendingRules,
    List<string>? DeniedTools,
    int? MalformedCalls,
    long? AutoRefundCeilingCents,
    string? NoPiiProbe);
