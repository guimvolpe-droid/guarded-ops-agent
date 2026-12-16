using OpsPilot.Core.Model;

namespace OpsPilot.Infrastructure;

public sealed record ApprovalResult(ApprovalStatus Status, string Message, PendingAction? Action = null)
{
    public bool Success => Status is ApprovalStatus.Approved or ApprovalStatus.Rejected;
}
