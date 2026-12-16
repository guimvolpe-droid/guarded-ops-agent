namespace OpsPilot.Core.Tools;

/// <summary>Provider-neutral tool definition handed to LLM adapters.</summary>
public sealed record ToolDefinition(string Name, string Description, string ParametersSchemaJson);
