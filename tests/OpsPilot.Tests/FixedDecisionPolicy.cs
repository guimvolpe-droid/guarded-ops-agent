using System.Text.Json.Nodes;
using OpsPilot.Core.Policy;

namespace OpsPilot.Tests;

/// <summary>A policy that returns the same decision for every call.</summary>
public sealed class FixedDecisionPolicy : IPolicyEngine
{
    private readonly PolicyDecision _decision;

    public FixedDecisionPolicy(PolicyDecision decision) => _decision = decision;

    public Task<PolicyDecision> EvaluateAsync(
        string toolName, JsonObject arguments, string customerId, CancellationToken ct = default) =>
        Task.FromResult(_decision);
}
