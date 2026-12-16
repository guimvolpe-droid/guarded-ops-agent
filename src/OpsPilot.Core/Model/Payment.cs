namespace OpsPilot.Core.Model;

/// <summary>Money is always integer cents. No floats near money.</summary>
public sealed class Payment
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public required long AmountCents { get; set; }
    public required long RefundedCents { get; set; }
    public required DateTimeOffset PaidAt { get; set; }
}
