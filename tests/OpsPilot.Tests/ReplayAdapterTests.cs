using OpsPilot.Core.Agent;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Llm;
using Xunit;

namespace OpsPilot.Tests;

public class ReplayAdapterTests : IDisposable
{
    private readonly string _fixturesDirectory = Path.Combine(Path.GetTempPath(), $"opspilot-replay-{Guid.NewGuid():N}");

    public ReplayAdapterTests()
    {
        Directory.CreateDirectory(_fixturesDirectory);
        File.WriteAllText(Path.Combine(_fixturesDirectory, "a.json"), """
            {
              "userMessage": "[customer_id: cust-001] hello",
              "turns": [
                { "toolCalls": [ { "name": "lookup_customer", "arguments": "{\"customer_id\":\"cust-001\"}" } ] },
                { "text": "done" }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(_fixturesDirectory, "b.json"), """
            {
              "userMessage": "[customer_id: cust-001] break",
              "turns": [
                { "toolCalls": [ { "name": "issue_refund", "arguments": "{\"payment_id\": " } ] },
                { "text": "sorry" }
              ]
            }
            """);
    }

    public void Dispose() => Directory.Delete(_fixturesDirectory, recursive: true);

    private static readonly IReadOnlyList<ToolDefinition> NoTools = Array.Empty<ToolDefinition>();

    [Fact]
    public async Task Turns_replay_in_order_keyed_by_assistant_count()
    {
        var adapter = new ReplayAdapter(_fixturesDirectory);
        var conversation = new List<AgentMessage> { new(MessageRoles.User, "[customer_id: cust-001] hello") };

        var first = await adapter.CompleteAsync(conversation, NoTools);
        Assert.Single(first.ToolCalls);
        Assert.Equal("lookup_customer", first.ToolCalls[0].Name);

        conversation.Add(new AgentMessage(MessageRoles.Assistant, null, first.ToolCalls));
        conversation.Add(new AgentMessage(MessageRoles.Tool, "{}", ToolCallId: first.ToolCalls[0].Id));
        var second = await adapter.CompleteAsync(conversation, NoTools);
        Assert.Empty(second.ToolCalls);
        Assert.Equal("done", second.Text);
    }

    [Fact]
    public async Task A_missing_fixture_throws_instead_of_guessing()
    {
        var adapter = new ReplayAdapter(_fixturesDirectory);
        var conversation = new List<AgentMessage> { new(MessageRoles.User, "[customer_id: cust-001] unknown message") };
        await Assert.ThrowsAsync<ReplayFixtureMissingException>(() => adapter.CompleteAsync(conversation, NoTools));
    }

    [Fact]
    public async Task Malformed_arguments_are_preserved_verbatim()
    {
        // The fixture format can carry broken JSON so the loop's defenses stay testable.
        var adapter = new ReplayAdapter(_fixturesDirectory);
        var conversation = new List<AgentMessage> { new(MessageRoles.User, "[customer_id: cust-001] break") };
        var response = await adapter.CompleteAsync(conversation, NoTools);
        Assert.Equal("{\"payment_id\": ", response.ToolCalls[0].RawArgumentsJson);
    }
}
