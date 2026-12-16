namespace OpsPilot.Core.Model;

/// <summary>Append-only. Nothing in the app updates or deletes audit rows.</summary>
public sealed class AuditEvent
{
    public long Id { get; set; }
    public required DateTimeOffset Timestamp { get; set; }
    public required string RunId { get; set; }
    public required string Actor { get; set; } // agent | policy | system | human:<name>
    public required string EventType { get; set; }
    public string? ToolName { get; set; }
    public required string DetailsJson { get; set; }
}
