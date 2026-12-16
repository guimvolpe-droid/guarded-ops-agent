namespace OpsPilot.Cli;

public sealed record EvalReport(List<ScenarioResult> Results)
{
    public int Passed => Results.Count(r => r.Passed);
    public int Failed => Results.Count(r => !r.Passed);
    /// <summary>True when every scenario passes or fails as its ExpectedToFail flag says.</summary>
    public bool MatchesExpectations => Results.All(r => r.Passed == !r.Scenario.ExpectedToFail);
}
