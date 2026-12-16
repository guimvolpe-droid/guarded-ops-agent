namespace OpsPilot.Core.Agent;

public static class AuditEventTypes
{
    public const string RunStarted = "run_started";
    public const string RunCompleted = "run_completed";
    public const string RunFailed = "run_failed";
    public const string LlmResponse = "llm_response";
    public const string MalformedToolCall = "malformed_tool_call";
    public const string PolicyDecision = "policy_decision";
    public const string ToolExecuted = "tool_executed";
    public const string ActionQueued = "action_queued";
    public const string ActionDenied = "action_denied";
    public const string HumanApproved = "human_approved";
    public const string HumanRejected = "human_rejected";
}
