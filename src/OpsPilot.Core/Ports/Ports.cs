using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Tools;

namespace OpsPilot.Core.Ports;

/// <summary>Read-only facts the policy engine needs. Implemented over EF Core in Infrastructure.</summary>
public interface IPolicyFacts
{
    Task<Payment?> GetPaymentAsync(string paymentId, CancellationToken ct = default);
    Task<Plan?> GetPlanAsync(string planId, CancellationToken ct = default);
    Task<Subscription?> GetActiveSubscriptionAsync(string customerId, CancellationToken ct = default);
    Task<long> GetCustomerRefundTotalSinceAsync(string customerId, DateTimeOffset since, CancellationToken ct = default);
}

/// <summary>The LLM behind the loop. Default implementation replays recorded fixtures offline.</summary>
public interface ILlmAdapter
{
    Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default);
}

/// <summary>Persistence seam for the agent loop: runs, pending actions, audit.</summary>
public interface IActionStore
{
    Task SaveRunAsync(AgentRun run, CancellationToken ct = default);
    Task UpdateRunAsync(AgentRun run, CancellationToken ct = default);
    Task SavePendingActionAsync(PendingAction action, CancellationToken ct = default);
    Task AppendAuditAsync(AuditEvent auditEvent, CancellationToken ct = default);
}
