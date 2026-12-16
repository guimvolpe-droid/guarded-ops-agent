using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using Xunit;

namespace OpsPilot.Tests;

public class ApprovalServiceTests
{
    private static async Task<PendingAction> QueueRefundAsync(TestWorld world, string paymentId, long amountCents)
    {
        var adapter = new ScriptedAdapter(
            new LlmResponse(null, [new ToolCallRequest("c1", "issue_refund",
                $$"""{"payment_id":"{{paymentId}}","amount_cents":{{amountCents}}}""")]),
            LlmResponse.OfText("Queued."));
        var outcome = await world.CreateRunner(adapter).RunAsync("cust-001", $"refund {paymentId}");
        return await world.Db.PendingActions.SingleAsync(a => a.Id == outcome.PendingActionIds.Single());
    }

    [Fact]
    public async Task Approving_executes_the_stored_call_and_audits_it()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);

        var result = await world.CreateApprovalService().ApproveAsync(action.Id, "guilherme", "verified with finance");

        Assert.True(result.Success);
        Assert.Equal(PendingActionStatus.Approved, result.Action!.Status);
        var payment = await world.Db.Payments.AsNoTracking().SingleAsync(p => p.Id == "pay-102");
        Assert.Equal(19900, payment.RefundedCents);
        var refund = await world.Db.Refunds.SingleAsync();
        Assert.Equal("human", refund.Source);
        var events = await world.Db.AuditEvents.Where(a => a.RunId == action.RunId).ToListAsync();
        Assert.Contains(events, e => e.EventType == AuditEventTypes.HumanApproved && e.Actor == "human:guilherme");
        Assert.Contains(events, e => e.EventType == AuditEventTypes.ToolExecuted && e.Actor == "human:guilherme");
    }

    [Fact]
    public async Task Rejecting_records_the_reason_and_executes_nothing()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);

        var result = await world.CreateApprovalService().RejectAsync(action.Id, "guilherme", "customer already compensated");

        Assert.True(result.Success);
        Assert.Equal(PendingActionStatus.Rejected, result.Action!.Status);
        Assert.Equal("customer already compensated", result.Action.DecisionNote);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
    }

    [Fact]
    public async Task Rejecting_without_a_reason_is_refused()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);

        var result = await world.CreateApprovalService().RejectAsync(action.Id, "guilherme", " ");

        Assert.False(result.Success);
        Assert.Equal(PendingActionStatus.Pending,
            (await world.Db.PendingActions.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task A_decided_action_cannot_be_approved_again()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);
        await world.CreateApprovalService().ApproveAsync(action.Id, "guilherme", null);

        var second = await world.CreateApprovalService().ApproveAsync(action.Id, "guilherme", null);

        Assert.False(second.Success);
        Assert.Contains("already", second.Message);
        Assert.Single(await world.Db.Refunds.ToListAsync());
    }

    [Fact]
    public async Task Approving_an_unknown_action_fails_cleanly()
    {
        await using var world = await TestWorld.CreateAsync();
        var result = await world.CreateApprovalService().ApproveAsync("pa-nope", "guilherme", null);
        Assert.False(result.Success);
        Assert.Null(result.Action);
    }

    [Fact]
    public async Task Approval_cannot_override_a_rule_that_hardened_while_the_action_waited()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);

        // While the action sat in the queue, the payment got fully refunded elsewhere.
        var payment = await world.Db.Payments.SingleAsync(p => p.Id == "pay-102");
        payment.RefundedCents = payment.AmountCents;
        await world.Db.SaveChangesAsync();

        var result = await world.CreateApprovalService().ApproveAsync(action.Id, "guilherme", null);

        Assert.False(result.Success);
        Assert.Contains("refund.over-remaining", result.Message);
        Assert.Equal(PendingActionStatus.Rejected, result.Action!.Status);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
    }
}
