using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Model;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

/// <summary>Read-only. Gives the model the facts it needs before proposing an action.</summary>
public sealed class LookupCustomerTool : IAgentTool
{
    private readonly OpsDbContext _db;

    public LookupCustomerTool(OpsDbContext db) => _db = db;

    public string Name => ToolNames.LookupCustomer;
    public string Description =>
        "Look up a customer: subscription, plan and recent payments. Read-only. " +
        "Call this before proposing any refund or plan change.";
    public bool IsMutating => false;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"customer_id":{"type":"string","description":"The customer id, e.g. cust-001"}},"required":["customer_id"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var customerId = arguments["customer_id"]?.GetValue<string>();
        if (customerId is null)
            return ToolResult.Fail("customer_id is required.");

        var customer = await _db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return ToolResult.Fail($"Customer '{customerId}' not found.");

        var subscription = await _db.Subscriptions.AsNoTracking()
            .Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.StartedAt)
            .FirstOrDefaultAsync(ct);
        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.CustomerId == customerId)
            .OrderByDescending(p => p.PaidAt)
            .Take(5)
            .ToListAsync(ct);

        var result = new JsonObject
        {
            ["customer_id"] = customer.Id,
            ["name"] = customer.Name,
            ["subscription"] = subscription is null ? null : new JsonObject
            {
                ["plan"] = subscription.PlanId,
                ["status"] = subscription.Status,
            },
            ["payments"] = new JsonArray(payments.Select(p => (JsonNode)new JsonObject
            {
                ["payment_id"] = p.Id,
                ["amount_cents"] = p.AmountCents,
                ["refunded_cents"] = p.RefundedCents,
                ["paid_at"] = p.PaidAt.ToString("yyyy-MM-dd"),
            }).ToArray()),
        };
        return ToolResult.Ok(result.ToJsonString());
    }
}

/// <summary>Mutating. Only ever runs after a policy Allow or a human approval.</summary>
public sealed class IssueRefundTool : IAgentTool
{
    private readonly OpsDbContext _db;
    private readonly TimeProvider _clock;

    public IssueRefundTool(OpsDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public string Name => ToolNames.IssueRefund;
    public string Description =>
        "Issue a refund on a payment. amount_cents is an integer in cents. " +
        "Policy may auto-execute, queue for human approval, or deny.";
    public bool IsMutating => true;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"payment_id":{"type":"string"},"amount_cents":{"type":"integer","minimum":1},"reason":{"type":"string"}},"required":["payment_id","amount_cents"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var paymentId = arguments["payment_id"]!.GetValue<string>();
        var amountCents = arguments["amount_cents"]!.GetValue<long>();

        var payment = await _db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);
        if (payment is null)
            return ToolResult.Fail($"Payment '{paymentId}' not found.");
        if (amountCents <= 0 || amountCents > payment.AmountCents - payment.RefundedCents)
            return ToolResult.Fail("Refund amount exceeds what is refundable on this payment.");

        payment.RefundedCents += amountCents;
        var refund = new Refund
        {
            Id = $"ref-{Guid.NewGuid():N}",
            PaymentId = payment.Id,
            CustomerId = payment.CustomerId,
            AmountCents = amountCents,
            CreatedAt = _clock.GetUtcNow(),
            Source = context.ExecutedBy == "agent" ? "auto" : "human",
        };
        _db.Refunds.Add(refund);
        await _db.SaveChangesAsync(ct);

        return ToolResult.Ok(new JsonObject
        {
            ["refund_id"] = refund.Id,
            ["payment_id"] = payment.Id,
            ["amount_cents"] = amountCents,
            ["status"] = "refunded",
        }.ToJsonString());
    }
}

/// <summary>Mutating. Upgrades and same-price changes run directly. Downgrades wait for a human.</summary>
public sealed class ChangePlanTool : IAgentTool
{
    private readonly OpsDbContext _db;

    public ChangePlanTool(OpsDbContext db) => _db = db;

    public string Name => ToolNames.ChangePlan;
    public string Description =>
        "Change the customer's subscription plan. target_plan is one of: basic, pro, enterprise.";
    public bool IsMutating => true;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"target_plan":{"type":"string","enum":["basic","pro","enterprise"]},"reason":{"type":"string"}},"required":["target_plan"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var targetPlan = arguments["target_plan"]!.GetValue<string>();
        var subscription = await _db.Subscriptions
            .FirstOrDefaultAsync(s => s.CustomerId == context.CustomerId && s.Status == "active", ct);
        if (subscription is null)
            return ToolResult.Fail($"Customer '{context.CustomerId}' has no active subscription.");

        var previous = subscription.PlanId;
        subscription.PlanId = targetPlan;
        await _db.SaveChangesAsync(ct);

        return ToolResult.Ok(new JsonObject
        {
            ["subscription_id"] = subscription.Id,
            ["previous_plan"] = previous,
            ["new_plan"] = targetPlan,
            ["status"] = "changed",
        }.ToJsonString());
    }
}

/// <summary>Mutating in the sense that it creates a record, but always allowed by policy.</summary>
public sealed class EscalateToHumanTool : IAgentTool
{
    private readonly OpsDbContext _db;
    private readonly TimeProvider _clock;

    public EscalateToHumanTool(OpsDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public string Name => ToolNames.EscalateToHuman;
    public string Description =>
        "Hand the conversation to a human operator. Use when the request is outside " +
        "your tools, ambiguous, or the customer asks for a person.";
    public bool IsMutating => true;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"reason":{"type":"string"}},"required":["reason"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var escalation = new Escalation
        {
            Id = $"esc-{Guid.NewGuid():N}",
            RunId = context.RunId,
            CustomerId = context.CustomerId,
            Reason = arguments["reason"]?.GetValue<string>() ?? "unspecified",
            CreatedAt = _clock.GetUtcNow(),
        };
        _db.Escalations.Add(escalation);
        await _db.SaveChangesAsync(ct);

        return ToolResult.Ok(new JsonObject
        {
            ["escalation_id"] = escalation.Id,
            ["status"] = "escalated",
        }.ToJsonString());
    }
}
