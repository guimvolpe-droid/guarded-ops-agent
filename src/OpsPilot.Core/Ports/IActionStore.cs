using OpsPilot.Core.Model;

namespace OpsPilot.Core.Ports;

/// <summary>Persistence seam for the agent loop: runs, pending actions, audit.</summary>
public interface IActionStore
{
    Task SaveRunAsync(AgentRun run, CancellationToken ct = default);
    Task UpdateRunAsync(AgentRun run, CancellationToken ct = default);
    Task SavePendingActionAsync(PendingAction action, CancellationToken ct = default);
    Task AppendAuditAsync(AuditEvent auditEvent, CancellationToken ct = default);
}
