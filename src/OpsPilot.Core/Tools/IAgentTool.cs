using System.Text.Json.Nodes;

namespace OpsPilot.Core.Tools;

/// <summary>
/// In-process tool contract. An MCP transport could plug in behind this interface later.
/// For now tools are plain C# classes, so the whole loop runs offline.
/// </summary>
public interface IAgentTool
{
    string Name { get; }
    string Description { get; }
    /// <summary>JSON Schema for the tool arguments, serialized as a JSON string.</summary>
    string ParametersSchemaJson { get; }
    /// <summary>Mutating tools never execute without a policy decision. Read-only tools skip the gate.</summary>
    bool IsMutating { get; }
    Task<ToolResult> ExecuteAsync(JsonObject arguments, ToolContext context, CancellationToken ct = default);
}
