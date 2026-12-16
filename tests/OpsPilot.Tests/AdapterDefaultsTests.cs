using OpsPilot.Infrastructure.Llm;
using Xunit;

namespace OpsPilot.Tests;

public class AdapterDefaultsTests
{
    [Fact]
    public void The_claude_adapter_defaults_to_the_current_opus_model()
    {
        Assert.Equal("claude-opus-5-5", AnthropicAdapter.DefaultModel);
    }
}
