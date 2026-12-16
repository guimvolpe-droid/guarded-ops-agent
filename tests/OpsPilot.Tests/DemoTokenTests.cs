using OpsPilot.Web;
using Xunit;

namespace OpsPilot.Tests;

public class DemoTokenTests
{
    [Theory]
    [InlineData("demo-token", true)]
    [InlineData("demo-tokeN", false)]
    [InlineData("demo", false)]
    [InlineData("demo-token-and-more", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_exact_token_matches(string? provided, bool expected)
    {
        Assert.Equal(expected, DemoToken.Matches(provided, "demo-token"));
    }
}
