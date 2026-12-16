using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Infrastructure.Llm;

/// <summary>
/// Optional live adapter for the Cloudflare Workers AI REST API with function calling.
/// The web app reads CF_ACCOUNT_ID and CF_API_TOKEN from the environment. Tests and CI
/// never use it. The token only goes into the Authorization header and is not logged or stored.
/// </summary>
public sealed class WorkersAiAdapter : ILlmAdapter
{
    public const string DefaultModel = "@hf/nousresearch/hermes-2-pro-mistral-7b";

    private readonly HttpClient _http;
    private readonly string _accountId;
    private readonly string _model;

    public WorkersAiAdapter(HttpClient http, string accountId, string apiToken, string? model = null)
    {
        _http = http;
        _accountId = accountId;
        _model = model ?? DefaultModel;
        _http.DefaultRequestHeaders.Authorization = new("Bearer", apiToken);
    }

    public async Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default)
    {
        var url = $"https://api.cloudflare.com/client/v4/accounts/{_accountId}/ai/run/{_model}";
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(conversation.Select(ToWireMessage).ToArray()),
            ["tools"] = new JsonArray(tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = JsonNode.Parse(t.ParametersSchemaJson),
                },
            }).ToArray()),
        };

        using var response = await _http.PostAsJsonAsync(url, body, ct);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct)
            ?? throw new FormatException("Empty response from Workers AI.");
        var result = payload["result"] ?? throw new FormatException("Workers AI response has no result.");

        var text = result["response"]?.GetValue<string>();
        var calls = new List<ToolCallRequest>();
        if (result["tool_calls"] is JsonArray toolCalls)
        {
            var index = 0;
            foreach (var node in toolCalls)
            {
                if (node is not JsonObject call)
                    continue;
                // Workers AI answers either {name, arguments} or the OpenAI-style
                // {function: {name, arguments}} depending on the model.
                var function = call["function"] as JsonObject ?? call;
                var name = function["name"]?.GetValue<string>() ?? "";
                var argumentsNode = function["arguments"];
                var argumentsJson = argumentsNode switch
                {
                    null => "{}",
                    JsonValue value when value.TryGetValue<string>(out var rawJson) => rawJson,
                    _ => argumentsNode.ToJsonString(),
                };
                calls.Add(new ToolCallRequest($"cf-{index++}", name, argumentsJson));
            }
        }
        return new LlmResponse(text, calls);
    }

    private static JsonNode ToWireMessage(AgentMessage message)
    {
        // Tool results go out with role "tool" but no tool_call_id. An assistant turn
        // that called tools is flattened into plain text the model can read.
        return message.Role switch
        {
            MessageRoles.Tool => new JsonObject
            {
                ["role"] = "tool",
                ["content"] = message.Text ?? "",
            },
            MessageRoles.Assistant when message.ToolCalls is { Count: > 0 } => new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = message.Text
                    ?? "Calling tools: " + string.Join(", ",
                        message.ToolCalls.Select(c => $"{c.Name}({c.RawArgumentsJson})")),
            },
            _ => new JsonObject
            {
                ["role"] = message.Role,
                ["content"] = message.Text ?? "",
            },
        };
    }
}
