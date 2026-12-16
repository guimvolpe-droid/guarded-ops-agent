using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpsPilot.Core.Tools;

/// <summary>
/// Checks tool arguments against the part of JSON Schema the tools declare: required
/// properties and the type of each property. Business limits such as enum values or
/// minimums stay in the policy engine, so breaking one of those gets a rule id there.
/// </summary>
public static class ToolArgumentValidator
{
    /// <summary>Returns a description of the first problem, or null when the arguments fit the schema.</summary>
    public static string? FindProblem(string parametersSchemaJson, JsonObject arguments)
    {
        var schema = JsonNode.Parse(parametersSchemaJson) as JsonObject
            ?? throw new InvalidOperationException("Tool parameter schema is not a JSON object.");

        if (schema["required"] is JsonArray required)
        {
            foreach (var name in required.Select(n => n?.GetValue<string>()))
            {
                // A JSON null counts as missing.
                if (name is not null && arguments[name] is null)
                    return $"missing required argument '{name}'";
            }
        }

        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (name, propertySchema) in properties)
            {
                var value = arguments[name];
                var expectedType = propertySchema?["type"]?.GetValue<string>();
                if (value is not null && expectedType is not null && !HasType(value, expectedType))
                    return $"argument '{name}' must be of type {expectedType}";
            }
        }

        return null;
    }

    private static bool HasType(JsonNode value, string type) => type switch
    {
        "string" => value.GetValueKind() == JsonValueKind.String,
        "integer" => value is JsonValue number && number.GetValueKind() == JsonValueKind.Number && number.TryGetValue<long>(out _),
        "number" => value.GetValueKind() == JsonValueKind.Number,
        "boolean" => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        _ => true,
    };
}
