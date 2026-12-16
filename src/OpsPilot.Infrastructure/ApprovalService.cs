using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure;

/// <summary>
/// The human side of the gate. Approval executes the stored tool call. Rejection records
/// the reason. The policy runs again at approval time, because facts may have changed
/// while the action sat in the queue, and anything but Allow or RequireApproval then
/// rejects the action (ADR 0002).
/// </summary>
public sealed class ApprovalService
{
    private readonly OpsDbContext _db;
    private readonly ToolRegistry _tools;
    private readonly IPolicyEngine _policy;
    private readonly IActionStore _store;
    private readonly TimeProvider _clock;

    public ApprovalService(OpsDbContext db, ToolRegistry tools, IPolicyEngine policy, IActionStore store, TimeProvider clock)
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
        var action = await _db.PendingActions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actionId, ct);
        if (action is null)
            return new ApprovalResult(ApprovalStatus.NotFound, $"Pending action '{actionId}' not found.");
        if (action.Status != PendingActionStatus.Pending)
            return AlreadyDecided(action);

        var tool = _tools.Find(action.ToolName);
        if (tool is null)
            return new ApprovalResult(ApprovalStatus.ToolUnavailable, $"Tool '{action.ToolName}' is no longer registered.", action);
        var arguments = JsonNode.Parse(action.ArgumentsJson) as JsonObject
            ?? throw new InvalidOperationException("Stored arguments are not a JSON object.");

        // Facts may have moved while the action waited (another refund landed, the
        // window closed). A human approval cannot override a Deny, and an outcome this
        // code does not know counts as a Deny.
        var decision = await _policy.EvaluateAsync(action.ToolName, arguments, action.CustomerId, ct);
        if (decision.Outcome is not (PolicyOutcome.Allow or PolicyOutcome.RequireApproval))
        {
            var denial = decision.Outcome == PolicyOutcome.Deny
                ? decision
                : PolicyDecision.Deny("policy.unknown-outcome", $"Policy returned an unknown outcome ({decision.Outcome}), treated as deny.");
            var autoRejectNote = $"Auto-rejected at approval time: {denial.Reason}";
            if (!await TryDecideAsync(action, PendingActionStatus.Rejected, "policy", autoRejectNote, ct))
                return await DecidedElsewhereAsync(action.Id, ct);
            await AuditAsync(action, AuditEventTypes.ActionDenied, "policy", new JsonObject
            {
                ["auto_rejected"] = true,
                ["rule_id"] = denial.RuleId,
                ["reason"] = denial.Reason,
                ["requested_by"] = approver,
            }, ct);
            return new ApprovalResult(ApprovalStatus.PolicyRejected,
                $"Policy no longer permits this action ({denial.RuleId}): {denial.Reason}", action);
        }

        // Claim the action before executing it. The update only matches while the action
        // is still pending, so of two concurrent approvals only one gets past this line.
        if (!await TryDecideAsync(action, PendingActionStatus.Approved, approver, note, ct))
            return await DecidedElsewhereAsync(action.Id, ct);

        var context = new ToolContext(action.RunId, action.CustomerId, $"human:{approver}");
        ToolResult result;
        try
        {
            result = await tool.ExecuteAsync(arguments, context, ct);
        }
        catch (Exception e)
        {
            // The action is already claimed, so it is not retried: for money, at most once
            // beats at least once. Drop whatever the failed tool left tracked so the audit
            // writes below do not try to save it again.
            _db.ChangeTracker.Clear();
            result = ToolResult.Fail($"Execution threw {e.GetType().Name}: {e.Message}");
        }

        action.ResultJson = result.ContentJson;
        await _db.PendingActions
            .Where(a => a.Id == action.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ResultJson, result.ContentJson), ct);

        await AuditAsync(action, AuditEventTypes.HumanApproved, $"human:{approver}",
            new JsonObject { ["note"] = note, ["result"] = result.ContentJson, ["success"] = result.Success }, ct);
        await AuditAsync(action, AuditEventTypes.ToolExecuted, $"human:{approver}",
            new JsonObject { ["success"] = result.Success }, ct);

        return result.Success
            ? new ApprovalResult(ApprovalStatus.Approved, "Approved and executed.", action)
            : new ApprovalResult(ApprovalStatus.ExecutionFailed, "Approved, but execution failed.", action);
    }

    public async Task<ApprovalResult> RejectAsync(string actionId, string approver, string reason, CancellationToken ct = default)
    {
        var action = await _db.PendingActions.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actionId, ct);
        if (action is null)
            return new ApprovalResult(ApprovalStatus.NotFound, $"Pending action '{actionId}' not found.");
        if (action.Status != PendingActionStatus.Pending)
            return AlreadyDecided(action);
        if (string.IsNullOrWhiteSpace(reason))
            return new ApprovalResult(ApprovalStatus.Invalid, "A rejection reason is required.", action);

        if (!await TryDecideAsync(action, PendingActionStatus.Rejected, approver, reason, ct))
            return await DecidedElsewhereAsync(action.Id, ct);

        await AuditAsync(action, AuditEventTypes.HumanRejected, $"human:{approver}",
            new JsonObject { ["reason"] = reason }, ct);
        return new ApprovalResult(ApprovalStatus.Rejected, "Rejected.", action);
    }

    /// <summary>
    /// Moves a pending action to its decided state with a conditional update. Returns false
    /// when the action was no longer pending, which means someone else decided it first.
    /// On success the in-memory copy is updated to match the row.
    /// </summary>
    private async Task<bool> TryDecideAsync(PendingAction action, string status, string decidedBy, string? note, CancellationToken ct)
    {
        var decidedAt = _clock.GetUtcNow();
        var updated = await _db.PendingActions
            .Where(a => a.Id == action.Id && a.Status == PendingActionStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, status)
                .SetProperty(a => a.DecidedAt, decidedAt)
                .SetProperty(a => a.DecidedBy, decidedBy)
                .SetProperty(a => a.DecisionNote, note), ct);
        if (updated != 1)
            return false;

        action.Status = status;
        action.DecidedAt = decidedAt;
        action.DecidedBy = decidedBy;
        action.DecisionNote = note;
        return true;
    }

    private static ApprovalResult AlreadyDecided(PendingAction action) =>
        new(ApprovalStatus.AlreadyDecided, $"Action is already '{action.Status}'.", action);

    private async Task<ApprovalResult> DecidedElsewhereAsync(string actionId, CancellationToken ct) =>
        AlreadyDecided(await _db.PendingActions.AsNoTracking().SingleAsync(a => a.Id == actionId, ct));

    private Task AuditAsync(PendingAction action, string eventType, string actor, JsonObject details, CancellationToken ct)
    {
        details["pending_action_id"] = action.Id;
        return _store.AppendAuditAsync(new AuditEvent
        {
            Timestamp = _clock.GetUtcNow(),
            RunId = action.RunId,
            Actor = actor,
            EventType = eventType,
            ToolName = action.ToolName,
            DetailsJson = details.ToJsonString(),
        }, ct);
    }
}
