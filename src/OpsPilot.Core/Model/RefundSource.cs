namespace OpsPilot.Core.Model;

/// <summary>Who triggered a refund: the agent under a policy Allow, or a human through the approval queue.</summary>
public static class RefundSource
{
    public const string Auto = "auto";
    public const string Human = "human";
}
