using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Infrastructure.Llm;

/// <summary>
/// Optional live adapter for the Claude API through the official Anthropic C# SDK,
/// with native tool use. Needs ANTHROPIC_API_KEY in the environment. Tests and CI
/// never use it.
/// </summary>
public sealed class AnthropicAdapter : ILlmAdapter, IDisposable
{
    private const int MaxOutputTokens = 2048;

    public const string DefaultModel = "claude-opus-5-5";

    private readonly AnthropicClient _client;
    private readonly string _model;

    public AnthropicAdapter(string? model = null)
    {
        _client = new AnthropicClient();
        _model = model ?? DefaultModel;
    }

    public async Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default)
    {
        var system = conversation.FirstOrDefault(m => m.Role == MessageRoles.System)?.Text;

        var request = new MessageCreateParams
        {
            Model = _model,
            MaxTokens = MaxOutputTokens,
            System = system ?? "",
            Messages = BuildMessages(conversation),
            Tools = tools.Select(t => (ToolUnion)ToSdkTool(t)).ToList(),
        };

        var response = await _client.Messages.Create(request, ct);

        string? text = null;
        var calls = new List<ToolCallRequest>();
        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var textBlock))
                text = (text ?? "") + textBlock.Text;
            else if (block.TryPickToolUse(out var toolUse))
                calls.Add(new ToolCallRequest(
                    toolUse.ID,
                    toolUse.Name,
                    SerializeInput(toolUse.Input)));
        }
        return new LlmResponse(text, calls);
    }

    private static List<MessageParam> BuildMessages(IReadOnlyList<AgentMessage> conversation)
    {
        var messages = new List<MessageParam>();
        foreach (var message in conversation)
        {
            switch (message.Role)
            {
                case MessageRoles.System:
                    break; // sent via the top-level System parameter
                case MessageRoles.User:
                    messages.Add(new MessageParam { Role = Role.User, Content = message.Text ?? "" });
                    break;
                case MessageRoles.Assistant:
                    var blocks = new List<ContentBlockParam>();
                    if (!string.IsNullOrEmpty(message.Text))
                        blocks.Add(new TextBlockParam { Text = message.Text });
                    foreach (var call in message.ToolCalls ?? [])
                    {
                        blocks.Add(new ToolUseBlockParam
                        {
                            ID = call.Id,
                            Name = call.Name,
                            Input = ParseInput(call.RawArgumentsJson),
                        });
                    }
                    messages.Add(new MessageParam { Role = Role.Assistant, Content = blocks });
                    break;
                case MessageRoles.Tool:
                    messages.Add(new MessageParam
                    {
                        Role = Role.User,
                        Content = new List<ContentBlockParam>
                        {
                            new ToolResultBlockParam
                            {
                                ToolUseID = message.ToolCallId ?? "",
                                Content = message.Text ?? "",
                            },
                        },
                    });
                    break;
            }
        }
        return messages;
    }

    private static Tool ToSdkTool(ToolDefinition definition)
    {
        var schema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(definition.ParametersSchemaJson)
            ?? throw new InvalidOperationException($"Tool '{definition.Name}' has an invalid schema.");
        return new Tool
        {
            Name = definition.Name,
            Description = definition.Description,
            InputSchema = InputSchema.FromRawUnchecked(schema),
        };
    }

    private static Dictionary<string, JsonElement> ParseInput(string rawJson)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(rawJson) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private static string SerializeInput(IReadOnlyDictionary<string, JsonElement>? input) =>
        input is null ? "{}" : JsonSerializer.Serialize(input);

    public void Dispose() => _client.Dispose();
}
