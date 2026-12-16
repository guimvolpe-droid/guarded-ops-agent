using System.Text.Json;
using System.Text.Json.Serialization;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;

namespace OpsPilot.Infrastructure.Llm;

/// <summary>
/// The default adapter. It replays a recorded script, keyed by the exact first user
/// message (the "[customer_id: ...]" prefix plus the redacted text). No network and fully
/// deterministic, so the loop, the eval and CI run offline. A missing fixture throws
/// instead of guessing.
/// </summary>
public sealed class ReplayAdapter : ILlmAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private readonly Dictionary<string, ReplayFixture> _byUserMessage = new(StringComparer.Ordinal);

    public ReplayAdapter(string fixturesDirectory)
    {
        if (!Directory.Exists(fixturesDirectory))
            throw new DirectoryNotFoundException($"Replay fixtures directory not found: '{fixturesDirectory}'.");

        foreach (var file in Directory.EnumerateFiles(fixturesDirectory, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var fixture = JsonSerializer.Deserialize<ReplayFixture>(File.ReadAllText(file), JsonOptions)
                ?? throw new InvalidOperationException($"Fixture '{file}' is empty.");
            if (fixture.UserMessage is null || fixture.Turns is null || fixture.Turns.Count == 0)
                throw new InvalidOperationException($"Fixture '{file}' needs userMessage and at least one turn.");
            _byUserMessage[fixture.UserMessage] = fixture;
        }
    }

    public Task<LlmResponse> CompleteAsync(
        IReadOnlyList<AgentMessage> conversation,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct = default)
    {
        var firstUser = conversation.FirstOrDefault(m => m.Role == MessageRoles.User)
            ?? throw new InvalidOperationException("Conversation has no user message.");

        if (!_byUserMessage.TryGetValue(firstUser.Text ?? "", out var fixture))
        {
            throw new ReplayFixtureMissingException(
                $"No replay fixture for user message: \"{firstUser.Text}\". The replay adapter only " +
                "answers conversations it has a recording for. Add a fixture under data/fixtures/replay " +
                "or switch Llm:Adapter to a live adapter (workers-ai, anthropic) with credentials.");
        }

        // The turn index is how many assistant responses the conversation already has.
        var turnIndex = conversation.Count(m => m.Role == MessageRoles.Assistant);
        if (turnIndex >= fixture.Turns!.Count)
        {
            throw new InvalidOperationException(
                $"Fixture for \"{fixture.UserMessage}\" has {fixture.Turns.Count} turns but " +
                $"turn {turnIndex} was requested. The script and the loop are out of sync.");
        }

        var turn = fixture.Turns[turnIndex];
        var calls = (turn.ToolCalls ?? [])
            .Select((c, i) => new ToolCallRequest($"call-{turnIndex}-{i}", c.Name ?? "", c.Arguments ?? "{}"))
            .ToList();
        return Task.FromResult(new LlmResponse(turn.Text, calls));
    }

    public sealed class ReplayFixture
    {
        public string? UserMessage { get; set; }
        public List<ReplayTurn>? Turns { get; set; }
    }

    public sealed class ReplayTurn
    {
        public string? Text { get; set; }
        public List<ReplayToolCall>? ToolCalls { get; set; }
    }

    public sealed class ReplayToolCall
    {
        public string? Name { get; set; }
        /// <summary>Raw string on purpose: fixtures can carry malformed JSON to test the loop's defenses.</summary>
        public string? Arguments { get; set; }
    }
}

public sealed class ReplayFixtureMissingException : Exception
{
    public ReplayFixtureMissingException(string message) : base(message) { }
}
