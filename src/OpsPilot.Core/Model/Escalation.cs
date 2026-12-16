namespace OpsPilot.Core.Model;

public sealed class Escalation
{
    public required string Id { get; set; }
    public required string RunId { get; set; }
    public required string CustomerId { get; set; }
    public required string Reason { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
}
