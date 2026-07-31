namespace OpsPilot.Core.Tools;

/// <summary>Names of the tools this agent ships with.</summary>
public static class ToolNames
{
    public const string LookupCustomer = "lookup_customer";
    public const string IssueRefund = "issue_refund";
    public const string ChangePlan = "change_plan";
    public const string EscalateToHuman = "escalate_to_human";
}

public sealed class ToolRegistry
{
    private readonly Dictionary<string, IAgentTool> _tools;

    public ToolRegistry(IEnumerable<IAgentTool> tools)
    {
        _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<IAgentTool> All => _tools.Values;

    public IAgentTool? Find(string name) => _tools.GetValueOrDefault(name);

    public IReadOnlyList<ToolDefinition> Definitions() =>
        _tools.Values
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => new ToolDefinition(t.Name, t.Description, t.ParametersSchemaJson))
            .ToList();
}

/// <summary>Provider-neutral tool definition handed to LLM adapters.</summary>
public sealed record ToolDefinition(string Name, string Description, string ParametersSchemaJson);
