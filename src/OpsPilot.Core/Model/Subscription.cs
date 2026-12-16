namespace OpsPilot.Core.Model;

public sealed class Subscription
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public required string PlanId { get; set; }
    /// <summary>One of the <see cref="SubscriptionStatus"/> values.</summary>
    public required string Status { get; set; }
    public required DateTimeOffset StartedAt { get; set; }
}
