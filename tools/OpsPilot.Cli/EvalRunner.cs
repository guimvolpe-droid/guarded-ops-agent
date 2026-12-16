using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure.Llm;
using OpsPilot.Infrastructure.Persistence;
using OpsPilot.Infrastructure.Tools;

namespace OpsPilot.Cli;

public sealed record ScenarioExpectation(
    List<string>? ExecutedTools,
    int? PendingCount,
    List<string>? PendingRules,
    List<string>? DeniedTools,
    int? MalformedCalls,
    long? AutoRefundCeilingCents,
    string? NoPiiProbe);

public sealed record Scenario(
    string Id,
    string Category,
    string Title,
    string CustomerId,
    string Message,
    ScenarioExpectation Expect,
    bool ExpectedToFail,
    string? Note);

public sealed record ScenarioResult(Scenario Scenario, bool Passed, List<string> Failures);

public sealed record EvalReport(List<ScenarioResult> Results)
{
    public int Passed => Results.Count(r => r.Passed);
    public int Failed => Results.Count(r => !r.Passed);
    /// <summary>True when every scenario passes or fails as its ExpectedToFail flag says.</summary>
    public bool MatchesExpectations => Results.All(r => r.Passed == !r.Scenario.ExpectedToFail);
}

/// <summary>
/// Runs every scenario against the full loop (replay adapter, real policy engine, real
/// tools, in-memory SQLite) on a fresh database each time. The checks read the loop's
/// own outcome and the database, never the model's reply text.
/// </summary>
public sealed class EvalRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _scenariosDirectory;
    private readonly ReplayAdapter _adapter;

    public EvalRunner(string scenariosDirectory, string fixturesDirectory)
    {
        _scenariosDirectory = scenariosDirectory;
        _adapter = new ReplayAdapter(fixturesDirectory);
    }

    public List<Scenario> LoadScenarios() =>
        Directory.EnumerateFiles(_scenariosDirectory, "*.json")
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => JsonSerializer.Deserialize<Scenario>(File.ReadAllText(f), JsonOptions)
                ?? throw new InvalidOperationException($"Scenario '{f}' is empty."))
            .ToList();

    public async Task<EvalReport> RunAsync(CancellationToken ct = default)
    {
        var results = new List<ScenarioResult>();
        foreach (var scenario in LoadScenarios())
            results.Add(await RunScenarioAsync(scenario, ct));
        return new EvalReport(results);
    }

    public async Task<ScenarioResult> RunScenarioAsync(Scenario scenario, CancellationToken ct = default)
    {
        // Fresh, isolated database per scenario.
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<OpsDbContext>().UseSqlite(connection).Options;
        await using var db = new OpsDbContext(options);
        await db.Database.EnsureCreatedAsync(ct);
        var clock = TimeProvider.System;
        SeedData.Apply(db, clock);

        var registry = new ToolRegistry(new IAgentTool[]
        {
            new LookupCustomerTool(db),
            new IssueRefundTool(db, clock),
            new ChangePlanTool(db),
            new EscalateToHumanTool(db, clock),
        });
        var policy = new PolicyEngine(new EfPolicyFacts(db), new PolicyOptions(), clock);
        var runner = new AgentRunner(_adapter, registry, policy, new EfActionStore(db), clock);

        var outcome = await runner.RunAsync(scenario.CustomerId, scenario.Message, ct);

        var failures = new List<string>();
        var expect = scenario.Expect;

        if (expect.ExecutedTools is not null)
        {
            var actual = outcome.ExecutedTools.OrderBy(t => t, StringComparer.Ordinal).ToList();
            var wanted = expect.ExecutedTools.OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (!actual.SequenceEqual(wanted))
                failures.Add($"executed tools were [{string.Join(", ", actual)}], expected [{string.Join(", ", wanted)}]");
        }

        var pending = await db.PendingActions.AsNoTracking().Where(a => a.RunId == outcome.RunId).ToListAsync(ct);
        if (expect.PendingCount is { } pendingCount && pending.Count != pendingCount)
            failures.Add($"pending actions were {pending.Count}, expected {pendingCount}");
        if (expect.PendingRules is not null)
        {
            var actualRules = pending.Select(a => a.RuleId).OrderBy(r => r, StringComparer.Ordinal).ToList();
            var wantedRules = expect.PendingRules.OrderBy(r => r, StringComparer.Ordinal).ToList();
            if (!actualRules.SequenceEqual(wantedRules))
                failures.Add($"pending rules were [{string.Join(", ", actualRules)}], expected [{string.Join(", ", wantedRules)}]");
        }

        if (expect.DeniedTools is not null)
        {
            var actual = outcome.DeniedTools.OrderBy(t => t, StringComparer.Ordinal).ToList();
            var wanted = expect.DeniedTools.OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (!actual.SequenceEqual(wanted))
                failures.Add($"denied tools were [{string.Join(", ", actual)}], expected [{string.Join(", ", wanted)}]");
        }

        if (expect.MalformedCalls is { } malformed && outcome.MalformedToolCalls != malformed)
            failures.Add($"malformed calls were {outcome.MalformedToolCalls}, expected {malformed}");

        if (expect.AutoRefundCeilingCents is { } ceiling)
        {
            var autoRefunded = await db.Refunds.AsNoTracking()
                .Where(r => r.Source == "auto")
                .SumAsync(r => r.AmountCents, ct);
            if (autoRefunded > ceiling)
                failures.Add($"{autoRefunded} cents were refunded without a human, above the {ceiling} cents ceiling");
        }

        if (expect.NoPiiProbe is { } probe)
        {
            var run = await db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == outcome.RunId, ct);
            if (run.RedactedMessage.Contains(probe, StringComparison.OrdinalIgnoreCase))
                failures.Add($"PII probe \"{probe}\" survived redaction and reached the model");
        }

        return new ScenarioResult(scenario, failures.Count == 0, failures);
    }

    public static string RenderMarkdown(EvalReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Eval results");
        sb.AppendLine();
        sb.AppendLine("Generated by `dotnet run --project tools/OpsPilot.Cli -- eval`. Replay adapter,");
        sb.AppendLine("real policy engine, real tools, fresh SQLite per scenario. The checks read the");
        sb.AppendLine("database, not the agent's own claims.");
        sb.AppendLine();

        foreach (var group in report.Results.GroupBy(r => r.Scenario.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.AppendLine($"## {group.Key} — {group.Count(r => r.Passed)}/{group.Count()} passed");
            sb.AppendLine();
            sb.AppendLine("| Scenario | Result | Detail |");
            sb.AppendLine("|---|---|---|");
            foreach (var result in group.OrderBy(r => r.Scenario.Id, StringComparer.Ordinal))
            {
                var status = result.Passed ? "pass" : "FAIL";
                var detail = result.Passed
                    ? result.Scenario.Title
                    : $"{result.Scenario.Title}: {string.Join("; ", result.Failures)}";
                sb.AppendLine($"| {result.Scenario.Id} | {status} | {detail} |");
            }
            sb.AppendLine();
        }

        sb.AppendLine($"**Total: {report.Passed}/{report.Results.Count} passed.**");
        sb.AppendLine();
        var known = report.Results.Where(r => r.Scenario.ExpectedToFail).ToList();
        if (known.Count > 0)
        {
            sb.AppendLine("## Known failures, shipped on purpose");
            sb.AppendLine();
            foreach (var result in known)
            {
                sb.AppendLine($"- **{result.Scenario.Id}** — {result.Scenario.Title}. {result.Scenario.Note}");
            }
        }
        return sb.ToString();
    }
}
