using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure;
using OpsPilot.Infrastructure.Persistence;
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

    [Fact]
    public async Task A_policy_auto_reject_at_approval_time_is_audited_as_policy()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);
        var payment = await world.Db.Payments.SingleAsync(p => p.Id == "pay-102");
        payment.RefundedCents = payment.AmountCents;
        await world.Db.SaveChangesAsync();

        await world.CreateApprovalService().ApproveAsync(action.Id, "guilherme", null);

        var events = await world.Db.AuditEvents.Where(a => a.RunId == action.RunId).ToListAsync();
        Assert.Contains(events, e => e.Actor == "policy" && e.DetailsJson.Contains("auto_rejected"));
        Assert.DoesNotContain(events, e => e.Actor == "human:guilherme" && e.EventType == AuditEventTypes.HumanRejected);
    }

    [Fact]
    public async Task An_unknown_policy_outcome_at_approval_time_executes_nothing()
    {
        await using var world = await TestWorld.CreateAsync();
        var action = await QueueRefundAsync(world, "pay-102", 19900);
        var policy = new FixedDecisionPolicy(new PolicyDecision((PolicyOutcome)99, "test.unknown", "Outcome the service does not know."));

        var result = await new ApprovalService(world.Db, world.Tools, policy, world.Store, world.Clock)
            .ApproveAsync(action.Id, "guilherme", null);

        Assert.False(result.Success);
        Assert.Empty(await world.Db.Refunds.ToListAsync());
        Assert.Equal(PendingActionStatus.Rejected,
            (await world.Db.PendingActions.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Two_parallel_approvals_of_the_same_action_execute_at_most_once()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"opspilot-race-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<OpsDbContext>()
            .UseSqlite($"Data Source={dbPath};Pooling=False").Options;
        var clock = new FixedTimeProvider();
        try
        {
            await using (var setup = new OpsDbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
                SeedData.Apply(setup, clock);
                setup.PendingActions.Add(new PendingAction
                {
                    Id = "pa-race",
                    RunId = "run-race",
                    CustomerId = "cust-002",
                    ToolName = ToolNames.EscalateToHuman,
                    ArgumentsJson = """{"reason":"race"}""",
                    RuleId = "test.queued",
                    Reason = "Queued by the test.",
                    Status = PendingActionStatus.Pending,
                    CreatedAt = clock.GetUtcNow(),
                });
                await setup.SaveChangesAsync();
            }

            var tool = new RendezvousTool(ToolNames.EscalateToHuman);
            var policy = new FixedDecisionPolicy(PolicyDecision.Allow("test.allow", "Allowed by the test."));
            await using var dbA = new OpsDbContext(options);
            await using var dbB = new OpsDbContext(options);
            ApprovalService ServiceOver(OpsDbContext db) =>
                new(db, new ToolRegistry([tool]), policy, new EfActionStore(db), clock);

            var results = await Task.WhenAll(
                Task.Run(() => ServiceOver(dbA).ApproveAsync("pa-race", "ana", null)),
                Task.Run(() => ServiceOver(dbB).ApproveAsync("pa-race", "bia", null)));

            Assert.Equal(1, tool.Executions);
            Assert.Single(results, r => r.Success);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(dbPath);
        }
    }
}
