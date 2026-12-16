namespace OpsPilot.Web;

public sealed record DecisionRequest(string Approver, string? Note = null, string? Reason = null);
