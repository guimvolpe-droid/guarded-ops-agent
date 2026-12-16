using OpsPilot.Core.Model;

namespace OpsPilot.Core.Ports;

/// <summary>Read-only facts the policy engine needs. Implemented over EF Core in Infrastructure.</summary>
public interface IPolicyFacts
{
    Task<Payment?> GetPaymentAsync(string paymentId, CancellationToken ct = default);
    Task<Plan?> GetPlanAsync(string planId, CancellationToken ct = default);
    Task<Subscription?> GetActiveSubscriptionAsync(string customerId, CancellationToken ct = default);
    Task<long> GetCustomerRefundTotalSinceAsync(string customerId, DateTimeOffset since, CancellationToken ct = default);
}
