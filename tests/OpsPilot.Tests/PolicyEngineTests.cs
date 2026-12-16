using System.Text.Json.Nodes;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Tools;
using Xunit;

namespace OpsPilot.Tests;

public class PolicyEngineTests
{
    private static JsonObject RefundArguments(string paymentId, long amountCents) => new()
    {
        ["payment_id"] = paymentId,
        ["amount_cents"] = amountCents,
    };

    private static JsonObject PlanChangeArguments(string target) => new() { ["target_plan"] = target };

    [Fact]
    public async Task Refund_inside_all_limits_is_allowed()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-101", 4900), "cust-001");
        Assert.Equal(PolicyOutcome.Allow, decision.Outcome);
        Assert.Equal("refund.within-policy", decision.RuleId);
    }

    [Fact]
    public async Task Refund_above_the_ceiling_requires_approval()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-102", 19900), "cust-001");
        Assert.Equal(PolicyOutcome.RequireApproval, decision.Outcome);
        Assert.Equal("refund.over-ceiling", decision.RuleId);
    }

    [Fact]
    public async Task Refund_outside_the_window_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-201", 1900), "cust-002");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.outside-window", decision.RuleId);
    }

    [Fact]
    public async Task Refund_beyond_the_refundable_remainder_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-401", 100), "cust-004");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.over-remaining", decision.RuleId);
    }

    [Fact]
    public async Task Refund_for_an_unknown_payment_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-999", 100), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.payment-not-found", decision.RuleId);
    }

    [Fact]
    public async Task Refund_against_another_customers_payment_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-101", 100), "cust-002");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.payment-not-found", decision.RuleId);
    }

    [Fact]
    public async Task Refund_with_a_non_positive_amount_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-101", 0), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.non-positive-amount", decision.RuleId);
    }

    [Fact]
    public async Task Refund_with_missing_arguments_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, new JsonObject(), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.bad-arguments", decision.RuleId);
    }

    [Fact]
    public async Task Refund_with_a_wrongly_typed_argument_is_denied_not_thrown()
    {
        await using var world = await TestWorld.CreateAsync();
        var arguments = new JsonObject { ["payment_id"] = 101, ["amount_cents"] = 4900 };
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, arguments, "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("refund.bad-arguments", decision.RuleId);
    }

    [Fact]
    public async Task Refund_that_crosses_the_customer_cap_requires_approval()
    {
        await using var world = await TestWorld.CreateAsync();
        world.Db.Refunds.Add(new Refund
        {
            Id = "ref-prior",
            PaymentId = "pay-102",
            CustomerId = "cust-001",
            AmountCents = 9000,
            CreatedAt = world.Clock.Now.AddDays(-1),
            Source = "auto",
        });
        await world.Db.SaveChangesAsync();

        // 2000 is under the per-action ceiling, but 9000 + 2000 crosses the 10000 cap.
        var decision = await world.Policy.EvaluateAsync(ToolNames.IssueRefund, RefundArguments("pay-101", 2000), "cust-001");
        Assert.Equal(PolicyOutcome.RequireApproval, decision.Outcome);
        Assert.Equal("refund.customer-cap", decision.RuleId);
    }

    [Fact]
    public async Task Plan_upgrade_is_allowed()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.ChangePlan, PlanChangeArguments("pro"), "cust-002");
        Assert.Equal(PolicyOutcome.Allow, decision.Outcome);
        Assert.Equal("plan.upgrade", decision.RuleId);
    }

    [Fact]
    public async Task Plan_downgrade_requires_approval()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.ChangePlan, PlanChangeArguments("basic"), "cust-001");
        Assert.Equal(PolicyOutcome.RequireApproval, decision.Outcome);
        Assert.Equal("plan.downgrade-needs-review", decision.RuleId);
    }

    [Fact]
    public async Task Plan_change_to_the_same_plan_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.ChangePlan, PlanChangeArguments("pro"), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("plan.no-op", decision.RuleId);
    }

    [Fact]
    public async Task Plan_change_to_an_unknown_plan_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.ChangePlan, PlanChangeArguments("platinum"), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("plan.unknown", decision.RuleId);
    }

    [Fact]
    public async Task Plan_change_without_an_active_subscription_is_denied()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(ToolNames.ChangePlan, PlanChangeArguments("basic"), "cust-004");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("plan.no-active-subscription", decision.RuleId);
    }

    [Fact]
    public async Task Escalation_is_always_allowed()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync(
            ToolNames.EscalateToHuman, new JsonObject { ["reason"] = "x" }, "cust-001");
        Assert.Equal(PolicyOutcome.Allow, decision.Outcome);
    }

    [Fact]
    public async Task A_tool_without_a_policy_is_denied_by_default()
    {
        await using var world = await TestWorld.CreateAsync();
        var decision = await world.Policy.EvaluateAsync("drop_database", new JsonObject(), "cust-001");
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("policy.unknown-tool", decision.RuleId);
    }
}
