namespace OpsPilot.Core.Agent;

/// <summary>
/// A tool call as the model produced it. Arguments stay a raw string on purpose:
/// models emit malformed JSON, and the loop must be able to represent and audit that
/// instead of crashing or silently guessing.
/// </summary>
public sealed record ToolCallRequest(string Id, string Name, string RawArgumentsJson);
