using System.Text.Json.Serialization;

namespace OpsPilot.Infrastructure;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ApprovalStatus
{
    Approved,
    Rejected,
    /// <summary>Approved and executed, but the tool reported a failure. The action stays approved and is not retried.</summary>
    ExecutionFailed,
    NotFound,
    AlreadyDecided,
    /// <summary>The policy denied the action when it was re-checked at approval time, so it was rejected.</summary>
    PolicyRejected,
    ToolUnavailable,
    Invalid,
}
