using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Model;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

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
            Source = context.ExecutedBy == "agent" ? RefundSource.Auto : RefundSource.Human,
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
