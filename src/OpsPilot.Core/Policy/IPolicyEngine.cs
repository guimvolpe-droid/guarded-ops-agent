using System.Text.Json.Nodes;

namespace OpsPilot.Core.Policy;

/// <summary>
/// The gate every mutating tool call passes through. The agent loop and the approval
/// service depend on this interface, so tests can feed them any decision, including
/// an outcome they do not know.
/// </summary>
public interface IPolicyEngine
{
    Task<PolicyDecision> EvaluateAsync(
        string toolName, JsonObject arguments, string customerId, CancellationToken ct = default);
}
