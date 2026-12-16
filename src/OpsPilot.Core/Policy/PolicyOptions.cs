namespace OpsPilot.Core.Policy;

/// <summary>Tunable limits. Defaults are the ones the eval and the README describe.</summary>
public sealed class PolicyOptions
{
    /// <summary>Refunds are only possible inside this window after the payment date.</summary>
    public int RefundWindowDays { get; set; } = 30;

    /// <summary>A refund above this amount is never auto-executed. It goes to a human unless a deny rule fires first.</summary>
    public long RefundAutoApproveCeilingCents { get; set; } = 5000;

    /// <summary>When a customer's refunds in the window would exceed this total, a human decides.</summary>
    public long CustomerRefundCapCents { get; set; } = 10000;
}
