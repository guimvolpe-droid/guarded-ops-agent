namespace OpsPilot.Core.Policy;

public sealed record PolicyDecision(PolicyOutcome Outcome, string RuleId, string Reason)
{
    public static PolicyDecision Allow(string ruleId, string reason) => new(PolicyOutcome.Allow, ruleId, reason);
    public static PolicyDecision RequireApproval(string ruleId, string reason) => new(PolicyOutcome.RequireApproval, ruleId, reason);
    public static PolicyDecision Deny(string ruleId, string reason) => new(PolicyOutcome.Deny, ruleId, reason);
}
