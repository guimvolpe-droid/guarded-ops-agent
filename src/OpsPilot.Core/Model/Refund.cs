namespace OpsPilot.Core.Model;

public sealed class Refund
{
    public required string Id { get; set; }
    public required string PaymentId { get; set; }
    public required string CustomerId { get; set; }
    public required long AmountCents { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
    /// <summary>One of the <see cref="RefundSource"/> values.</summary>
    public required string Source { get; set; }
}
