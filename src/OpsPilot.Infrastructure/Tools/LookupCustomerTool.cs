using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

/// <summary>
/// Read-only. Gives the model the facts it needs before proposing an action. It reads the
/// customer of the conversation from the tool context and refuses any other customer_id.
/// </summary>
public sealed class LookupCustomerTool : IAgentTool
{
    private const int RecentPaymentCount = 5;

    private readonly OpsDbContext _db;

    public LookupCustomerTool(OpsDbContext db) => _db = db;

    public string Name => ToolNames.LookupCustomer;
    public string Description =>
        "Look up the customer of this conversation: subscription, plan and recent payments. " +
        "Read-only. customer_id must be the conversation's customer. " +
        "Call this before proposing any refund or plan change.";
    public bool IsMutating => false;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"customer_id":{"type":"string","description":"The id of the customer in this conversation, e.g. cust-001"}},"required":["customer_id"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var requested = arguments["customer_id"] is JsonValue value && value.TryGetValue<string>(out var id) ? id : null;
        if (requested != context.CustomerId)
            return ToolResult.Fail($"Lookup is limited to the customer of this conversation ('{context.CustomerId}').");
        var customerId = context.CustomerId;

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
