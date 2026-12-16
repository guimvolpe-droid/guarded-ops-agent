using System.Text.Json.Nodes;
using OpsPilot.Core.Model;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Persistence;

namespace OpsPilot.Infrastructure.Tools;

/// <summary>Mutating in the sense that it creates a record, but always allowed by policy.</summary>
public sealed class EscalateToHumanTool : IAgentTool
{
    private readonly OpsDbContext _db;
    private readonly TimeProvider _clock;

    public EscalateToHumanTool(OpsDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public string Name => ToolNames.EscalateToHuman;
    public string Description =>
        "Hand the conversation to a human operator. Use when the request is outside " +
        "your tools, ambiguous, or the customer asks for a person.";
    public bool IsMutating => true;

    public string ParametersSchemaJson => """
        {"type":"object","properties":{"reason":{"type":"string"}},"required":["reason"],"additionalProperties":false}
        """;

    public async Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default)
    {
        var escalation = new Escalation
        {
            Id = $"esc-{Guid.NewGuid():N}",
            RunId = context.RunId,
            CustomerId = context.CustomerId,
            Reason = arguments["reason"]?.GetValue<string>() ?? "unspecified",
            CreatedAt = _clock.GetUtcNow(),
        };
        _db.Escalations.Add(escalation);
        await _db.SaveChangesAsync(ct);

        return ToolResult.Ok(new JsonObject
        {
            ["escalation_id"] = escalation.Id,
            ["status"] = "escalated",
        }.ToJsonString());
    }
}
