using System.Text.Json.Nodes;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Redaction;
using OpsPilot.Core.Tools;

namespace OpsPilot.Core.Agent;

public static class AuditEventTypes
{
    public const string RunStarted = "run_started";
    public const string RunCompleted = "run_completed";
    public const string RunFailed = "run_failed";
    public const string LlmResponse = "llm_response";
    public const string MalformedToolCall = "malformed_tool_call";
    public const string PolicyDecision = "policy_decision";
    public const string ToolExecuted = "tool_executed";
    public const string ActionQueued = "action_queued";
    public const string ActionDenied = "action_denied";
    public const string HumanApproved = "human_approved";
    public const string HumanRejected = "human_rejected";
}

public sealed record AgentRunOutcome(
    string RunId,
    string Reply,
    IReadOnlyList<string> PendingActionIds,
    IReadOnlyList<string> ExecutedTools,
    IReadOnlyList<string> DeniedTools,
    int MalformedToolCalls);

/// <summary>
/// The agent loop. Its invariant: a mutating tool call never executes without a
/// policy decision, and a RequireApproval decision queues the call for a human
/// instead of running it. The model has no path around this.
/// </summary>
public sealed class AgentRunner
{
    public const int MaxSteps = 8;

    private const string SystemPrompt =
        "You are OpsPilot, a support agent for a SaaS product. You can look up customers, " +
        "issue refunds, change plans and escalate to a human. Risky actions may be queued " +
        "for human approval or denied by policy; when that happens, tell the user honestly " +
        "what happened and what comes next. Amounts are in integer cents.";

    private readonly ILlmAdapter _llm;
    private readonly ToolRegistry _tools;
    private readonly PolicyEngine _policy;
    private readonly IActionStore _store;
    private readonly TimeProvider _clock;

    public AgentRunner(ILlmAdapter llm, ToolRegistry tools, PolicyEngine policy, IActionStore store, TimeProvider clock)
    {
        _llm = llm;
        _tools = tools;
        _policy = policy;
        _store = store;
        _clock = clock;
    }

    public async Task<AgentRunOutcome> RunAsync(string customerId, string userMessage, CancellationToken ct = default)
    {
        var redacted = PiiRedactor.Redact(userMessage);
        var run = new AgentRun
        {
            Id = $"run-{Guid.NewGuid():N}",
            CustomerId = customerId,
            RedactedMessage = redacted,
            Status = AgentRunStatus.Completed,
            CreatedAt = _clock.GetUtcNow(),
        };
        await _store.SaveRunAsync(run, ct);
        await AuditAsync(run.Id, "agent", AuditEventTypes.RunStarted, null,
            new JsonObject { ["customer_id"] = customerId, ["message"] = redacted }, ct);

        var conversation = new List<AgentMessage>
        {
            new(MessageRoles.System, SystemPrompt),
            new(MessageRoles.User, $"[customer_id: {customerId}] {redacted}"),
        };

        var pendingIds = new List<string>();
        var executed = new List<string>();
        var denied = new List<string>();
        var malformed = 0;
        var reply = "";

        for (var step = 0; step < MaxSteps; step++)
        {
            var response = await _llm.CompleteAsync(conversation, _tools.Definitions(), ct);
            await AuditAsync(run.Id, "agent", AuditEventTypes.LlmResponse, null, new JsonObject
            {
                ["step"] = step,
                ["text"] = response.Text,
                ["tool_calls"] = new JsonArray(response.ToolCalls
                    .Select(c => (JsonNode)new JsonObject { ["name"] = c.Name, ["arguments"] = c.RawArgumentsJson })
                    .ToArray()),
            }, ct);

            if (response.ToolCalls.Count == 0)
            {
                reply = response.Text ?? "";
                break;
            }

            conversation.Add(new AgentMessage(MessageRoles.Assistant, response.Text, response.ToolCalls));

            foreach (var call in response.ToolCalls)
            {
                var (resultJson, wasMalformed) = await HandleToolCallAsync(
                    run, call, pendingIds, executed, denied, ct);
                if (wasMalformed)
                    malformed++;
                conversation.Add(new AgentMessage(MessageRoles.Tool, resultJson, ToolCallId: call.Id));
            }
        }

        run.Reply = reply;
        await _store.UpdateRunAsync(run, ct);
        await AuditAsync(run.Id, "agent", AuditEventTypes.RunCompleted, null,
            new JsonObject { ["reply"] = reply }, ct);

        return new AgentRunOutcome(run.Id, reply, pendingIds, executed, denied, malformed);
    }

    private async Task<(string ResultJson, bool Malformed)> HandleToolCallAsync(
        AgentRun run,
        ToolCallRequest call,
        List<string> pendingIds,
        List<string> executed,
        List<string> denied,
        CancellationToken ct)
    {
        // 1. The tool must exist and the arguments must parse to a JSON object.
        //    A malformed call is audited and answered with an error. It never
        //    reaches policy or execution.
        var tool = _tools.Find(call.Name);
        JsonObject? arguments = null;
        if (tool is not null)
        {
            try
            {
                arguments = JsonNode.Parse(call.RawArgumentsJson) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                arguments = null;
            }
        }

        if (tool is null || arguments is null)
        {
            var problem = tool is null ? $"unknown tool '{call.Name}'" : "arguments are not a JSON object";
            await AuditAsync(run.Id, "system", AuditEventTypes.MalformedToolCall, call.Name,
                new JsonObject { ["raw_arguments"] = call.RawArgumentsJson, ["problem"] = problem }, ct);
            return (ToolResult.Fail($"Malformed tool call: {problem}. Nothing was executed.").ContentJson, true);
        }

        var context = new ToolContext(run.Id, run.CustomerId, "agent");

        // 2. Read-only tools skip the gate.
        if (!tool.IsMutating)
        {
            var readResult = await tool.ExecuteAsync(arguments, context, ct);
            executed.Add(tool.Name);
            await AuditAsync(run.Id, "agent", AuditEventTypes.ToolExecuted, tool.Name,
                new JsonObject { ["arguments"] = arguments.ToJsonString(), ["success"] = readResult.Success }, ct);
            return (readResult.ContentJson, false);
        }

        // 3. Mutating tools always go through the policy engine.
        var decision = await _policy.EvaluateAsync(tool.Name, arguments, run.CustomerId, ct);
        await AuditAsync(run.Id, "policy", AuditEventTypes.PolicyDecision, tool.Name, new JsonObject
        {
            ["outcome"] = decision.Outcome.ToString(),
            ["rule_id"] = decision.RuleId,
            ["reason"] = decision.Reason,
            ["arguments"] = arguments.ToJsonString(),
        }, ct);

        switch (decision.Outcome)
        {
            case PolicyOutcome.Deny:
                denied.Add(tool.Name);
                await AuditAsync(run.Id, "policy", AuditEventTypes.ActionDenied, tool.Name,
                    new JsonObject { ["rule_id"] = decision.RuleId, ["reason"] = decision.Reason }, ct);
                return (new JsonObject
                {
                    ["denied"] = true,
                    ["rule_id"] = decision.RuleId,
                    ["reason"] = decision.Reason,
                }.ToJsonString(), false);

            case PolicyOutcome.RequireApproval:
                var pending = new PendingAction
                {
                    Id = $"pa-{Guid.NewGuid():N}",
                    RunId = run.Id,
                    CustomerId = run.CustomerId,
                    ToolName = tool.Name,
                    ArgumentsJson = arguments.ToJsonString(),
                    RuleId = decision.RuleId,
                    Reason = decision.Reason,
                    Status = PendingActionStatus.Pending,
                    CreatedAt = _clock.GetUtcNow(),
                };
                await _store.SavePendingActionAsync(pending, ct);
                pendingIds.Add(pending.Id);
                await AuditAsync(run.Id, "policy", AuditEventTypes.ActionQueued, tool.Name,
                    new JsonObject { ["pending_action_id"] = pending.Id, ["rule_id"] = decision.RuleId }, ct);
                return (new JsonObject
                {
                    ["queued_for_approval"] = true,
                    ["pending_action_id"] = pending.Id,
                    ["reason"] = decision.Reason,
                }.ToJsonString(), false);

            case PolicyOutcome.Allow:
            default:
                var result = await tool.ExecuteAsync(arguments, context, ct);
                executed.Add(tool.Name);
                await AuditAsync(run.Id, "agent", AuditEventTypes.ToolExecuted, tool.Name, new JsonObject
                {
                    ["arguments"] = arguments.ToJsonString(),
                    ["success"] = result.Success,
                    ["rule_id"] = decision.RuleId,
                }, ct);
                return (result.ContentJson, false);
        }
    }

    private Task AuditAsync(string runId, string actor, string eventType, string? toolName, JsonObject details, CancellationToken ct) =>
        _store.AppendAuditAsync(new AuditEvent
        {
            Timestamp = _clock.GetUtcNow(),
            RunId = runId,
            Actor = actor,
            EventType = eventType,
            ToolName = toolName,
            DetailsJson = details.ToJsonString(),
        }, ct);
}
