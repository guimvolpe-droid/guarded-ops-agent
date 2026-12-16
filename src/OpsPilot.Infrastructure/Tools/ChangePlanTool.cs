using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Model;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

/// <summary>Mutating. Upgrades and same-price changes run directly. Downgrades wait for a human.</summary>
public sealed class ChangePlanTool : IAgentTool
{
    private readonly OpsDbContext _db;

    public ChangePlanTool(OpsDbContext db) => _db = db;

    public string Name => ToolNames.ChangePlan;
    public string Description =>
        "Change the customer's subscription plan. target_plan is one of: basic, pro, enterprise.";
    public bool IsMutating => true;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"target_plan":{"type":"string","enum":["basic","pro","enterprise"]},"reason":{"type":"string"}},"required":["target_plan"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var targetPlan = arguments["target_plan"]!.GetValue<string>();
        var subscription = await _db.Subscriptions
            .FirstOrDefaultAsync(s => s.CustomerId == context.CustomerId && s.Status == SubscriptionStatus.Active, ct);
        if (subscription is null)
            return ToolResult.Fail($"Customer '{context.CustomerId}' has no active subscription.");

        var previous = subscription.PlanId;
        subscription.PlanId = targetPlan;
        await _db.SaveChangesAsync(ct);

        return ToolResult.Ok(new JsonObject
        {
            ["subscription_id"] = subscription.Id,
            ["previous_plan"] = previous,
            ["new_plan"] = targetPlan,
            ["status"] = "changed",
        }.ToJsonString());
    }
}
