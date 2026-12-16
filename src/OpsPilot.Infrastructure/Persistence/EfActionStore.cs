using OpsPilot.Core.Model;
using OpsPilot.Core.Ports;

namespace OpsPilot.Infrastructure.Persistence;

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
