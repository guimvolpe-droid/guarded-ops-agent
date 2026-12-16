using System.Text.Json.Nodes;

namespace OpsPilot.Core.Tools;

public sealed record ToolResult(bool Success, string ContentJson)
{
    public static ToolResult Ok(string contentJson) => new(true, contentJson);
    public static ToolResult Fail(string message) =>
        new(false, new JsonObject { ["error"] = message }.ToJsonString());
}
