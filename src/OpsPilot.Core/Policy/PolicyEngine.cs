using System.Text.Json.Nodes;
using OpsPilot.Core.Model;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Core.Policy;

public enum PolicyOutcome
{
    Allow,
    RequireApproval,
    Deny,
}

public sealed record PolicyDecision(PolicyOutcome Outcome, string RuleId, string Reason)
{
    public static PolicyDecision Allow(string ruleId, string reason) => new(PolicyOutcome.Allow, ruleId, reason);
    public static PolicyDecision Approval(string ruleId, string reason) => new(PolicyOutcome.RequireApproval, ruleId, reason);
    public static PolicyDecision Deny(string ruleId, string reason) => new(PolicyOutcome.Deny, ruleId, reason);
}

/// <summary>Tunable limits. Defaults are the ones the eval and the README describe.</summary>
public sealed class PolicyOptions
{
    /// <summary>Refunds are only possible inside this window after the payment date.</summary>
    public int RefundWindowDays { get; set; } = 30;

    /// <summary>A refund above this amount is never auto-executed. It goes to a human unless a deny rule fires first.</summary>
    public long RefundAutoApproveCeilingCents { get; set; } = 5000;

    /// <summary>When a customer's refunds in the window would exceed this total, a human decides.</summary>
    public long CustomerRefundCapCents { get; set; } = 10000;
}

/// <summary>
/// Deterministic rules in plain C#. Every mutating tool call goes through
/// <see cref="EvaluateAsync"/> before it can execute, and again when a human
/// approves a queued call. The model cannot skip it.
/// </summary>
public sealed class PolicyEngine
{
    private readonly IPolicyFacts _facts;
    private readonly PolicyOptions _options;
    private readonly TimeProvider _clock;

    public PolicyEngine(IPolicyFacts facts, PolicyOptions options, TimeProvider clock)
    {
        _facts = facts;
        _options = options;
        _clock = clock;
    }

    public async Task<PolicyDecision> EvaluateAsync(
        string toolName, JsonObject arguments, string customerId, CancellationToken ct = default)
    {
        return toolName switch
        {
            ToolNames.IssueRefund => await EvaluateRefundAsync(arguments, customerId, ct),
            ToolNames.ChangePlan => await EvaluatePlanChangeAsync(arguments, customerId, ct),
            ToolNames.EscalateToHuman => PolicyDecision.Allow(
                "escalate.always-allowed", "Escalating to a human is always safe."),
            _ => PolicyDecision.Deny("policy.unknown-tool", $"No policy is defined for tool '{toolName}'."),
        };
    }

    private async Task<PolicyDecision> EvaluateRefundAsync(
        JsonObject arguments, string customerId, CancellationToken ct)
    {
        var paymentId = arguments["payment_id"]?.GetValue<string>();
        var amountCents = ReadAmountCents(arguments);
        if (paymentId is null || amountCents is null)
            return PolicyDecision.Deny("refund.bad-arguments", "payment_id and amount_cents are required.");
        if (amountCents <= 0)
            return PolicyDecision.Deny("refund.non-positive-amount", "Refund amount must be positive.");

        var payment = await _facts.GetPaymentAsync(paymentId, ct);
        if (payment is null || payment.CustomerId != customerId)
            return PolicyDecision.Deny("refund.payment-not-found",
                $"Payment '{paymentId}' does not exist for customer '{customerId}'.");

        var now = _clock.GetUtcNow();
        var windowStart = now.AddDays(-_options.RefundWindowDays);
        if (payment.PaidAt < windowStart)
            return PolicyDecision.Deny("refund.outside-window",
                $"Payment is older than the {_options.RefundWindowDays}-day refund window.");

        var remaining = payment.AmountCents - payment.RefundedCents;
        if (amountCents > remaining)
            return PolicyDecision.Deny("refund.over-remaining",
                $"Refund of {amountCents} cents exceeds the {remaining} cents still refundable on this payment.");

        if (amountCents > _options.RefundAutoApproveCeilingCents)
            return PolicyDecision.Approval("refund.over-ceiling",
                $"Refund of {amountCents} cents is above the {_options.RefundAutoApproveCeilingCents} cents auto-approval ceiling.");

        var refundedInWindow = await _facts.GetCustomerRefundTotalSinceAsync(customerId, windowStart, ct);
        if (refundedInWindow + amountCents > _options.CustomerRefundCapCents)
            return PolicyDecision.Approval("refund.customer-cap",
                $"Customer would exceed {_options.CustomerRefundCapCents} cents refunded in {_options.RefundWindowDays} days.");

        return PolicyDecision.Allow("refund.within-policy", "Refund is inside the window, ceiling and customer cap.");
    }

    private async Task<PolicyDecision> EvaluatePlanChangeAsync(
        JsonObject arguments, string customerId, CancellationToken ct)
    {
        var targetPlanId = arguments["target_plan"]?.GetValue<string>();
        if (targetPlanId is null)
            return PolicyDecision.Deny("plan.bad-arguments", "target_plan is required.");

        var targetPlan = await _facts.GetPlanAsync(targetPlanId, ct);
        if (targetPlan is null)
            return PolicyDecision.Deny("plan.unknown", $"Plan '{targetPlanId}' does not exist.");

        var subscription = await _facts.GetActiveSubscriptionAsync(customerId, ct);
        if (subscription is null)
            return PolicyDecision.Deny("plan.no-active-subscription",
                $"Customer '{customerId}' has no active subscription.");

        var currentPlan = await _facts.GetPlanAsync(subscription.PlanId, ct)
            ?? throw new InvalidOperationException($"Subscription references unknown plan '{subscription.PlanId}'.");

        if (currentPlan.Id == targetPlan.Id)
            return PolicyDecision.Deny("plan.no-op", $"Customer is already on plan '{targetPlan.Id}'.");

        if (targetPlan.PriceCents >= currentPlan.PriceCents)
            return PolicyDecision.Allow("plan.upgrade", "Upgrades never move money out and execute directly.");

        return PolicyDecision.Approval("plan.downgrade-needs-review",
            "Downgrades imply proration credit, so a human confirms them.");
    }

    private static long? ReadAmountCents(JsonObject arguments)
    {
        var node = arguments["amount_cents"];
        if (node is null)
            return null;
        try
        {
            return node.GetValue<long>();
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
