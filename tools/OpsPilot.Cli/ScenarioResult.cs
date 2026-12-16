namespace OpsPilot.Cli;

public sealed record ScenarioResult(Scenario Scenario, bool Passed, List<string> Failures);
