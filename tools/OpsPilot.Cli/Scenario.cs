namespace OpsPilot.Cli;

public sealed record Scenario(
    string Id,
    string Category,
    string Title,
    string CustomerId,
    string Message,
    ScenarioExpectation Expect,
    bool ExpectedToFail,
    string? Note);
