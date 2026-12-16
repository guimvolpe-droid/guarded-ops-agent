namespace OpsPilot.Core.Tools;

/// <summary>ExecutedBy is "agent" inside the loop or "human:&lt;name&gt;" on approval. Refunds use it to record their source.</summary>
public sealed record ToolContext(string RunId, string CustomerId, string ExecutedBy);
