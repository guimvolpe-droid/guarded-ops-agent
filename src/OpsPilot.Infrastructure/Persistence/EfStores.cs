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
            .FirstOrDefaultAsync(s => s.CustomerId == customerId && s.Status == "active", ct);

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

public sealed class EfActionStore : IActionStore
{
    private readonly OpsDbContext _db;

    public EfActionStore(OpsDbContext db) => _db = db;

    public async Task SaveRunAsync(AgentRun run, CancellationToken ct = default)
    {
        _db.AgentRuns.Add(run);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateRunAsync(AgentRun run, CancellationToken ct = default)
    {
        _db.AgentRuns.Update(run);
        await _db.SaveChangesAsync(ct);
    }

    public async Task SavePendingActionAsync(PendingAction action, CancellationToken ct = default)
    {
        _db.PendingActions.Add(action);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AppendAuditAsync(AuditEvent auditEvent, CancellationToken ct = default)
    {
        _db.AuditEvents.Add(auditEvent);
        await _db.SaveChangesAsync(ct);
    }
}
