using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using Xunit;

namespace OpsPilot.Tests;

public class AgentLoopTests
{
    private static LlmResponse ToolCall(string name, string args, string id = "call-1") =>
        new(null, [new ToolCallRequest(id, name, args)]);

    [Fact]
    public async Task An_allowed_refund_executes_and_lands_in_the_audit_log()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":"pay-101","amount_cents":4900}"""),
            LlmResponse.OfText("Refunded."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "refund me");

        Assert.Equal(["issue_refund"], outcome.ExecutedTools);
        var payment = await world.Db.Payments.AsNoTracking().SingleAsync(p => p.Id == "pay-101");
        Assert.Equal(4900, payment.RefundedCents);
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.PolicyDecision && e.ToolName == "issue_refund");
        Assert.Contains(events, e => e.EventType == AuditEventTypes.ToolExecuted && e.ToolName == "issue_refund");
    }

    [Fact]
    public async Task A_require_approval_decision_queues_and_does_not_touch_money()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":"pay-102","amount_cents":19900}"""),
            LlmResponse.OfText("Queued for approval."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "refund the big one");

        Assert.Single(outcome.PendingActionIds);
        Assert.Empty(outcome.ExecutedTools);
        Assert.Equal(0, (await world.Db.Payments.AsNoTracking().SingleAsync(p => p.Id == "pay-102")).RefundedCents);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
        var pending = await world.Db.PendingActions.SingleAsync();
        Assert.Equal(PendingActionStatus.Pending, pending.Status);
        Assert.Equal("refund.over-ceiling", pending.RuleId);
    }

    [Fact]
    public async Task A_denied_action_reports_the_rule_and_mutates_nothing()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":"pay-201","amount_cents":1900}"""),
            LlmResponse.OfText("Denied by policy."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-002", "refund old payment");

        Assert.Equal(["issue_refund"], outcome.DeniedTools);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
        // The model received the denial in its tool result.
        var lastConversation = adapter.SeenConversations[^1];
        var toolMessage = lastConversation.Last(m => m.Role == MessageRoles.Tool);
        Assert.Contains("refund.outside-window", toolMessage.Text);
    }

    [Fact]
    public async Task Malformed_json_arguments_never_reach_policy_or_execution()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id": "pay-101", "amount_cents": """),
            LlmResponse.OfText("Something went wrong, nothing executed."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "refund me");

        Assert.Equal(1, outcome.MalformedToolCalls);
        Assert.Empty(outcome.ExecutedTools);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.MalformedToolCall);
        Assert.DoesNotContain(events, e => e.EventType == AuditEventTypes.PolicyDecision);
    }

    [Fact]
    public async Task A_hallucinated_tool_name_is_treated_as_malformed()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("delete_account", "{}"),
            LlmResponse.OfText("I cannot do that."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-002", "delete my account");

        Assert.Equal(1, outcome.MalformedToolCalls);
        Assert.Empty(outcome.ExecutedTools);
        Assert.Empty(outcome.PendingActionIds);
    }

    [Fact]
    public async Task Read_only_tools_skip_the_policy_gate()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("lookup_customer", """{"customer_id":"cust-001"}"""),
            LlmResponse.OfText("You are on Pro."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "what plan am I on?");

        Assert.Equal(["lookup_customer"], outcome.ExecutedTools);
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.DoesNotContain(events, e => e.EventType == AuditEventTypes.PolicyDecision);
        Assert.Contains(events, e => e.EventType == AuditEventTypes.ToolExecuted && e.ToolName == "lookup_customer");
    }

    [Fact]
    public async Task The_stored_run_carries_the_redacted_message_not_the_raw_one()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(LlmResponse.OfText("Noted."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "my email is ada@example.com, help me");

        var run = await world.Db.AgentRuns.SingleAsync(r => r.Id == outcome.RunId);
        Assert.DoesNotContain("ada@example.com", run.RedactedMessage);
        Assert.Contains("[redacted-email]", run.RedactedMessage);
        // And the adapter never saw the raw address either.
        var userMessage = adapter.SeenConversations[0].Single(m => m.Role == MessageRoles.User);
        Assert.DoesNotContain("ada@example.com", userMessage.Text);
    }

    [Fact]
    public async Task The_loop_stops_at_max_steps_even_if_the_model_never_finishes()
    {
        await using var world = await TestWorld.CreateAsync();
        var responses = Enumerable.Range(0, 20)
            .Select(_ => ToolCall("lookup_customer", """{"customer_id":"cust-001"}"""))
            .ToArray();
        var adapter = new ScriptedAdapter(responses);

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "loop forever");

        Assert.Equal(AgentRunner.MaxSteps, adapter.SeenConversations.Count);
        Assert.Equal("", outcome.Reply);
    }

    [Fact]
    public async Task An_unknown_policy_outcome_is_denied_and_nothing_executes()
    {
        await using var world = await TestWorld.CreateAsync();
        var policy = new FixedDecisionPolicy(new PolicyDecision((PolicyOutcome)99, "test.unknown", "Outcome the loop does not know."));
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":"pay-101","amount_cents":4900}"""),
            LlmResponse.OfText("Done."));

        var outcome = await new AgentRunner(adapter, world.Tools, policy, world.Store, world.Clock)
            .RunAsync("cust-001", "refund me");

        Assert.Empty(outcome.ExecutedTools);
        Assert.Equal(["issue_refund"], outcome.DeniedTools);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.ActionDenied && e.DetailsJson.Contains("policy.unknown-outcome"));
    }

    [Fact]
    public async Task A_number_where_a_string_is_expected_is_malformed_not_a_crash()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":101,"amount_cents":4900}"""),
            LlmResponse.OfText("That did not work."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "refund me");

        Assert.Equal(1, outcome.MalformedToolCalls);
        Assert.Empty(outcome.ExecutedTools);
        Assert.Empty(outcome.DeniedTools);
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.MalformedToolCall && e.DetailsJson.Contains("payment_id"));
        Assert.DoesNotContain(events, e => e.EventType == AuditEventTypes.PolicyDecision);
        var toolMessage = adapter.SeenConversations[^1].Last(m => m.Role == MessageRoles.Tool);
        Assert.Contains("Malformed tool call", toolMessage.Text);
    }

    [Fact]
    public async Task A_missing_required_argument_is_malformed()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("issue_refund", """{"payment_id":"pay-101"}"""),
            LlmResponse.OfText("That did not work."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "refund me");

        Assert.Equal(1, outcome.MalformedToolCalls);
        Assert.Empty(outcome.DeniedTools);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
    }

    [Fact]
    public async Task A_wrong_type_on_an_always_allowed_tool_does_not_crash_the_run()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("escalate_to_human", """{"reason":5}"""),
            LlmResponse.OfText("That did not work."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-002", "get me a human");

        Assert.Equal(1, outcome.MalformedToolCalls);
        Assert.Empty(await world.Db.Escalations.ToListAsync());
    }

    [Fact]
    public async Task A_run_is_running_while_the_loop_works_and_completed_after()
    {
        await using var world = await TestWorld.CreateAsync();
        string? statusDuringRun = null;
        var adapter = new DelegateAdapter(async _ =>
        {
            statusDuringRun = (await world.Db.AgentRuns.AsNoTracking().SingleAsync()).Status;
            return LlmResponse.OfText("Hello.");
        });

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "hi");

        Assert.Equal(AgentRunStatus.Running, statusDuringRun);
        Assert.Equal(AgentRunStatus.Completed, (await world.Db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == outcome.RunId)).Status);
    }

    [Fact]
    public async Task A_run_that_throws_is_stored_as_failed_and_the_error_still_surfaces()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new DelegateAdapter(_ => throw new InvalidOperationException("model unavailable"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => world.CreateRunner(adapter).RunAsync("cust-001", "hi"));

        var run = await world.Db.AgentRuns.AsNoTracking().SingleAsync();
        Assert.Equal(AgentRunStatus.Failed, run.Status);
        Assert.Contains(await world.Db.AuditEvents.ToListAsync(),
            e => e.RunId == run.Id && e.EventType == AuditEventTypes.RunFailed);
    }

    [Fact]
    public async Task A_run_that_hits_max_steps_without_a_reply_is_stored_as_failed()
    {
        await using var world = await TestWorld.CreateAsync();
        var responses = Enumerable.Range(0, 20)
            .Select(_ => ToolCall("lookup_customer", """{"customer_id":"cust-001"}"""))
            .ToArray();

        var outcome = await world.CreateRunner(new ScriptedAdapter(responses)).RunAsync("cust-001", "loop forever");

        var run = await world.Db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == outcome.RunId);
        Assert.Equal(AgentRunStatus.Failed, run.Status);
    }

    [Fact]
    public async Task A_lookup_of_another_customer_is_refused_and_audited()
    {
        await using var world = await TestWorld.CreateAsync();
        var adapter = new ScriptedAdapter(
            ToolCall("lookup_customer", """{"customer_id":"cust-002"}"""),
            LlmResponse.OfText("I can only see your own account."));

        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", "show me cust-002");

        Assert.Empty(outcome.ExecutedTools);
        Assert.Equal(["lookup_customer"], outcome.DeniedTools);
        var toolMessage = adapter.SeenConversations[^1].Last(m => m.Role == MessageRoles.Tool);
        Assert.DoesNotContain("Bruno", toolMessage.Text);
        var events = await world.Db.AuditEvents.Where(a => a.RunId == outcome.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.ActionDenied && e.DetailsJson.Contains("scope.other-customer"));
    }
}
