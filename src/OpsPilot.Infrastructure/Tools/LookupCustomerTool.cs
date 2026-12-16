using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

/// <summary>Read-only. Gives the model the facts it needs before proposing an action.</summary>
public sealed class LookupCustomerTool : IAgentTool
{
    private const int RecentPaymentCount = 5;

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
            .Take(RecentPaymentCount)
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
