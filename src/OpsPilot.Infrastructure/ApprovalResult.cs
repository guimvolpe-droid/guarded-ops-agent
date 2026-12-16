using OpsPilot.Core.Model;

namespace OpsPilot.Infrastructure;

public sealed record ApprovalResult(bool Success, string Message, PendingAction? Action = null);
