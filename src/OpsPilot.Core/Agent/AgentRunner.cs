using System.Text.Json.Nodes;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Redaction;
using OpsPilot.Core.Tools;

namespace OpsPilot.Core.Agent;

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
    private readonly IPolicyEngine _policy;
    private readonly IActionStore _store;
    private readonly TimeProvider _clock;

    public AgentRunner(ILlmAdapter llm, ToolRegistry tools, IPolicyEngine policy, IActionStore store, TimeProvider clock)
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
            Status = AgentRunStatus.Running,
            CreatedAt = _clock.GetUtcNow(),
        };
        await _store.SaveRunAsync(run, ct);
        await AuditAsync(run.Id, "agent", AuditEventTypes.RunStarted, null,
            new JsonObject { ["customer_id"] = customerId, ["message"] = redacted }, ct);

        try
        {
            return await RunLoopAsync(run, customerId, redacted, ct);
        }
        catch (Exception e)
        {
            await TryMarkFailedAsync(run, e);
            throw;
        }
    }

    private async Task<AgentRunOutcome> RunLoopAsync(AgentRun run, string customerId, string redacted, CancellationToken ct)
    {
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
        var finished = false;

        for (var step = 0; step < MaxSteps; step++)
        {
            var response = await _llm.CompleteAsync(conversation, _tools.GetDefinitions(), ct);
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
                finished = true;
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
        if (finished)
        {
            run.Status = AgentRunStatus.Completed;
            await _store.UpdateRunAsync(run, ct);
            await AuditAsync(run.Id, "agent", AuditEventTypes.RunCompleted, null,
                new JsonObject { ["reply"] = reply }, ct);
        }
        else
        {
            run.Status = AgentRunStatus.Failed;
            await _store.UpdateRunAsync(run, ct);
            await AuditAsync(run.Id, "system", AuditEventTypes.RunFailed, null,
                new JsonObject { ["error"] = $"No final reply after {MaxSteps} steps." }, ct);
        }

        return new AgentRunOutcome(run.Id, reply, pendingIds, executed, denied, malformed, run.Status);
    }

    // The original exception matters more than this bookkeeping, so a failure here is
    // dropped and the caller still gets the original error. CancellationToken.None keeps
    // a cancelled request from also skipping the Failed status.
    private async Task TryMarkFailedAsync(AgentRun run, Exception error)
    {
        try
        {
            run.Status = AgentRunStatus.Failed;
            await _store.UpdateRunAsync(run, CancellationToken.None);
            await AuditAsync(run.Id, "system", AuditEventTypes.RunFailed, null,
                new JsonObject { ["error"] = $"{error.GetType().Name}: {error.Message}" }, CancellationToken.None);
        }
        catch (Exception)
        {
        }
    }

    private async Task<(string ResultJson, bool Malformed)> HandleToolCallAsync(
        AgentRun run,
        ToolCallRequest call,
        List<string> pendingIds,
        List<string> executed,
        List<string> denied,
        CancellationToken ct)
    {
        // 1. The tool must exist, the arguments must parse to a JSON object and fit the
        //    tool's schema (required arguments, types). A malformed call is audited and
        //    answered with an error. It never reaches policy or execution.
        var tool = _tools.Find(call.Name);
        JsonObject? arguments = null;
        string? problem;
        if (tool is null)
        {
            problem = $"unknown tool '{call.Name}'";
        }
        else
        {
            try
            {
                arguments = JsonNode.Parse(call.RawArgumentsJson) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                arguments = null;
            }
            problem = arguments is null
                ? "arguments are not a JSON object"
                : ToolArgumentValidator.FindProblem(tool.ParametersSchemaJson, arguments);
        }

        if (tool is null || arguments is null || problem is not null)
        {
            await AuditAsync(run.Id, "system", AuditEventTypes.MalformedToolCall, call.Name,
                new JsonObject { ["raw_arguments"] = call.RawArgumentsJson, ["problem"] = problem }, ct);
            return (ToolResult.Fail($"Malformed tool call: {problem}. Nothing was executed.").ContentJson, true);
        }

        var context = new ToolContext(run.Id, run.CustomerId, "agent");

        // 2. A call about another customer is refused before it runs, read-only or not.
        //    Same idea as the policy's cross-customer refund rule, applied to every tool.
        if (arguments["customer_id"] is JsonNode requestedCustomer
            && !(requestedCustomer is JsonValue value && value.TryGetValue<string>(out var requestedId) && requestedId == run.CustomerId))
        {
            return (await DenyAsync(run, tool.Name, PolicyDecision.Deny("scope.other-customer",
                $"This conversation is about customer '{run.CustomerId}'. Other customers are out of scope."), denied, ct), false);
        }

        // 3. Read-only tools skip the policy engine.
        if (!tool.IsMutating)
        {
            var readResult = await tool.ExecuteAsync(arguments, context, ct);
            executed.Add(tool.Name);
            await AuditAsync(run.Id, "agent", AuditEventTypes.ToolExecuted, tool.Name,
                new JsonObject { ["arguments"] = arguments.ToJsonString(), ["success"] = readResult.Success }, ct);
            return (readResult.ContentJson, false);
        }

        // 4. Mutating tools always go through the policy engine.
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
                var result = await tool.ExecuteAsync(arguments, context, ct);
                executed.Add(tool.Name);
                await AuditAsync(run.Id, "agent", AuditEventTypes.ToolExecuted, tool.Name, new JsonObject
                {
                    ["arguments"] = arguments.ToJsonString(),
                    ["success"] = result.Success,
                    ["rule_id"] = decision.RuleId,
                }, ct);
                return (result.ContentJson, false);

            case PolicyOutcome.Deny:
                return (await DenyAsync(run, tool.Name, decision, denied, ct), false);

            default:
                // Fail closed: an outcome this code does not know is a deny.
                return (await DenyAsync(run, tool.Name, PolicyDecision.Deny("policy.unknown-outcome",
                    $"Policy returned an unknown outcome ({decision.Outcome}), treated as deny."), denied, ct), false);
        }
    }

    private async Task<string> DenyAsync(AgentRun run, string toolName, PolicyDecision decision, List<string> denied, CancellationToken ct)
    {
        denied.Add(toolName);
        await AuditAsync(run.Id, "policy", AuditEventTypes.ActionDenied, toolName,
            new JsonObject { ["rule_id"] = decision.RuleId, ["reason"] = decision.Reason }, ct);
        return new JsonObject
        {
            ["denied"] = true,
            ["rule_id"] = decision.RuleId,
            ["reason"] = decision.Reason,
        }.ToJsonString();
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
