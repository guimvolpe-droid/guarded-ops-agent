namespace OpsPilot.Core.Model;

/// <summary>A mutating tool call the policy engine refused to auto-execute. Waits for a human.</summary>
public sealed class PendingAction
{
    public required string Id { get; set; }
    public required string RunId { get; set; }
    public required string CustomerId { get; set; }
    public required string ToolName { get; set; }
    public required string ArgumentsJson { get; set; }
    public required string RuleId { get; set; }
    public required string Reason { get; set; }
    public required string Status { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }
    public string? ResultJson { get; set; }
}
