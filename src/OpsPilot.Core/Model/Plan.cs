namespace OpsPilot.Core.Model;

public sealed class Plan
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required long PriceCents { get; set; }
}
