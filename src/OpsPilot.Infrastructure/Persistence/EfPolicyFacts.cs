using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Model;
using OpsPilot.Core.Ports;

namespace OpsPilot.Infrastructure.Persistence;

public sealed class EfPolicyFacts : IPolicyFacts
{
    private readonly OpsDbContext _db;

    public EfPolicyFacts(OpsDbContext db) => _db = db;

    public Task<Payment?> GetPaymentAsync(string paymentId, CancellationToken ct = default) =>
        _db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId, ct);

    public Task<Plan?> GetPlanAsync(string planId, CancellationToken ct = default) =>
        _db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == planId, ct);

    public Task<Subscription?> GetActiveSubscriptionAsync(string customerId, CancellationToken ct = default) =>
        _db.Subscriptions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.CustomerId == customerId && s.Status == SubscriptionStatus.Active, ct);

    public async Task<long> GetCustomerRefundTotalSinceAsync(
        string customerId, DateTimeOffset since, CancellationToken ct = default)
    {
        var amounts = await _db.Refunds.AsNoTracking()
            .Where(r => r.CustomerId == customerId && r.CreatedAt >= since)
            .Select(r => r.AmountCents)
            .ToListAsync(ct);
        return amounts.Sum();
    }
}
