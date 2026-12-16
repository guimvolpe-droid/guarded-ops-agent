using System.Text.Json.Nodes;
using OpsPilot.Core.Tools;
using Xunit;

namespace OpsPilot.Tests;

public class AgentToolTests
{
    [Fact]
    public async Task Lookup_only_reads_the_customer_of_the_conversation()
    {
        await using var world = await TestWorld.CreateAsync();
        var tool = world.Tools.Find(ToolNames.LookupCustomer)!;

        var result = await tool.ExecuteAsync(
            new JsonObject { ["customer_id"] = "cust-002" }, new ToolContext("run-test", "cust-001", "agent"));

        Assert.False(result.Success);
        Assert.DoesNotContain("Bruno", result.ContentJson);
    }
}
