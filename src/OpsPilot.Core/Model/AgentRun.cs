namespace OpsPilot.Core.Model;

public sealed class AgentRun
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    /// <summary>The user message after PII redaction. The raw message is never stored.</summary>
    public required string RedactedMessage { get; set; }
    public required string Status { get; set; }
    public string? Reply { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
}
