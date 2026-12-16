namespace OpsPilot.Core.Model;

/// <summary>Synthetic SaaS customer. All data in this system is generated, never real.</summary>
public sealed class Customer
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
}
