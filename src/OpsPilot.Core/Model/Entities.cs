namespace OpsPilot.Core.Model;

/// <summary>Synthetic SaaS customer. All data in this system is generated, never real.</summary>
public sealed class Customer
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
}

public sealed class Plan
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required long PriceCents { get; set; }
}

public sealed class Subscription
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public required string PlanId { get; set; }
    public required string Status { get; set; } // active | canceled
    public required DateTimeOffset StartedAt { get; set; }
}

/// <summary>Money is always integer cents. No floats near money.</summary>
public sealed class Payment
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public required long AmountCents { get; set; }
    public required long RefundedCents { get; set; }
    public required DateTimeOffset PaidAt { get; set; }
}

public sealed class Refund
{
    public required string Id { get; set; }
    public required string PaymentId { get; set; }
    public required string CustomerId { get; set; }
    public required long AmountCents { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
    /// <summary>"auto" when the policy allowed it, "human" when it went through the approval queue.</summary>
    public required string Source { get; set; }
}

public sealed class Escalation
{
    public required string Id { get; set; }
    public required string RunId { get; set; }
    public required string CustomerId { get; set; }
    public required string Reason { get; set; }
    public required DateTimeOffset CreatedAt { get; set; }
}

public static class PendingActionStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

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

public static class AgentRunStatus
{
    public const string Completed = "completed";
    public const string Failed = "failed";
}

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
