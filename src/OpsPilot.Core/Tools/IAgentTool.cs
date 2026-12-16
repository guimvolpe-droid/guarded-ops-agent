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

/// <summary>ExecutedBy is "agent" inside the loop or "human:&lt;name&gt;" on approval. Refunds use it to record their source.</summary>
public sealed record ToolContext(string RunId, string CustomerId, string ExecutedBy);

public sealed record ToolResult(bool Success, string ContentJson)
{
    public static ToolResult Ok(string contentJson) => new(true, contentJson);
    public static ToolResult Fail(string message) =>
        new(false, new JsonObject { ["error"] = message }.ToJsonString());
}
