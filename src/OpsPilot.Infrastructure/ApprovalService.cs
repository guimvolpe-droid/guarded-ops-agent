using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure;

public sealed record ApprovalResult(bool Success, string Message, PendingAction? Action = null);

/// <summary>
/// The human side of the gate. Approval executes the stored tool call. Rejection records
/// the reason. The policy runs again at approval time, because facts may have changed
/// while the action sat in the queue, and a Deny outcome then rejects the action (ADR 0002).
/// </summary>
public sealed class ApprovalService
{
    private readonly OpsDbContext _db;
    private readonly ToolRegistry _tools;
    private readonly PolicyEngine _policy;
    private readonly IActionStore _store;
    private readonly TimeProvider _clock;

    public ApprovalService(OpsDbContext db, ToolRegistry tools, PolicyEngine policy, IActionStore store, TimeProvider clock)
    {
        _db = db;
        _tools = tools;
        _policy = policy;
        _store = store;
        _clock = clock;
    }

    public Task<List<PendingAction>> ListAsync(string? status = null, CancellationToken ct = default)
    {
        var query = _db.PendingActions.AsNoTracking().OrderByDescending(a => a.CreatedAt).AsQueryable();
        if (status is not null)
            query = query.Where(a => a.Status == status);
        return query.ToListAsync(ct);
    }

    public async Task<ApprovalResult> ApproveAsync(string actionId, string approver, string? note, CancellationToken ct = default)
    {
        var action = await _db.PendingActions.FirstOrDefaultAsync(a => a.Id == actionId, ct);
        if (action is null)
            return new ApprovalResult(false, $"Pending action '{actionId}' not found.");
        if (action.Status != PendingActionStatus.Pending)
            return new ApprovalResult(false, $"Action is already '{action.Status}'.");

        var tool = _tools.Find(action.ToolName);
        if (tool is null)
            return new ApprovalResult(false, $"Tool '{action.ToolName}' is no longer registered.");
        var arguments = JsonNode.Parse(action.ArgumentsJson) as JsonObject
            ?? throw new InvalidOperationException("Stored arguments are not a JSON object.");

        // Facts may have moved while the action waited (another refund landed, the
        // window closed). A human approval cannot override a hard Deny.
        var decision = await _policy.EvaluateAsync(action.ToolName, arguments, action.CustomerId, ct);
        if (decision.Outcome == PolicyOutcome.Deny)
        {
            action.Status = PendingActionStatus.Rejected;
            action.DecidedAt = _clock.GetUtcNow();
            action.DecidedBy = "policy";
            action.DecisionNote = $"Auto-rejected at approval time: {decision.Reason}";
            await _db.SaveChangesAsync(ct);
            await AuditAsync(action, AuditEventTypes.HumanRejected, approver,
                new JsonObject { ["auto_rejected"] = true, ["rule_id"] = decision.RuleId, ["reason"] = decision.Reason }, ct);
            return new ApprovalResult(false,
                $"Policy no longer permits this action ({decision.RuleId}): {decision.Reason}", action);
        }

        var context = new ToolContext(action.RunId, action.CustomerId, $"human:{approver}");
        var result = await tool.ExecuteAsync(arguments, context, ct);

        action.Status = PendingActionStatus.Approved;
        action.DecidedAt = _clock.GetUtcNow();
        action.DecidedBy = approver;
        action.DecisionNote = note;
        action.ResultJson = result.ContentJson;
        await _db.SaveChangesAsync(ct);

        await AuditAsync(action, AuditEventTypes.HumanApproved, approver,
            new JsonObject { ["note"] = note, ["result"] = result.ContentJson, ["success"] = result.Success }, ct);
        await _store.AppendAuditAsync(new AuditEvent
        {
            Timestamp = _clock.GetUtcNow(),
            RunId = action.RunId,
            Actor = $"human:{approver}",
            EventType = AuditEventTypes.ToolExecuted,
            ToolName = action.ToolName,
            DetailsJson = new JsonObject
            {
                ["pending_action_id"] = action.Id,
                ["success"] = result.Success,
            }.ToJsonString(),
        }, ct);

        return new ApprovalResult(result.Success,
            result.Success ? "Approved and executed." : "Approved, but execution failed.", action);
    }

    public async Task<ApprovalResult> RejectAsync(string actionId, string approver, string reason, CancellationToken ct = default)
    {
        var action = await _db.PendingActions.FirstOrDefaultAsync(a => a.Id == actionId, ct);
        if (action is null)
            return new ApprovalResult(false, $"Pending action '{actionId}' not found.");
        if (action.Status != PendingActionStatus.Pending)
            return new ApprovalResult(false, $"Action is already '{action.Status}'.");
        if (string.IsNullOrWhiteSpace(reason))
            return new ApprovalResult(false, "A rejection reason is required.");

        action.Status = PendingActionStatus.Rejected;
        action.DecidedAt = _clock.GetUtcNow();
        action.DecidedBy = approver;
        action.DecisionNote = reason;
        await _db.SaveChangesAsync(ct);

        await AuditAsync(action, AuditEventTypes.HumanRejected, approver,
            new JsonObject { ["reason"] = reason }, ct);
        return new ApprovalResult(true, "Rejected.", action);
    }

    private Task AuditAsync(PendingAction action, string eventType, string approver, JsonObject details, CancellationToken ct)
    {
        details["pending_action_id"] = action.Id;
        return _store.AppendAuditAsync(new AuditEvent
        {
            Timestamp = _clock.GetUtcNow(),
            RunId = action.RunId,
            Actor = $"human:{approver}",
            EventType = eventType,
            ToolName = action.ToolName,
            DetailsJson = details.ToJsonString(),
        }, ct);
    }
}
