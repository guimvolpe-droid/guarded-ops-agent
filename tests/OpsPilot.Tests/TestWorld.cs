using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure;
using OpsPilot.Infrastructure.Persistence;
using OpsPilot.Infrastructure.Tools;

namespace OpsPilot.Tests;

/// <summary>Full object graph over a fresh in-memory SQLite, seeded, with a fixed clock.</summary>
public sealed class TestWorld : IAsyncDisposable
{
    public required SqliteConnection Connection { get; init; }
    public required OpsDbContext Db { get; init; }
    public required FixedTimeProvider Clock { get; init; }
    public required ToolRegistry Tools { get; init; }
    public required PolicyEngine Policy { get; init; }
    public required EfActionStore Store { get; init; }

    public static async Task<TestWorld> CreateAsync(PolicyOptions? options = null)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<OpsDbContext>().UseSqlite(connection).Options;
        var db = new OpsDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        var clock = new FixedTimeProvider();
        SeedData.Apply(db, clock);

        var registry = new ToolRegistry(new IAgentTool[]
        {
            new LookupCustomerTool(db),
            new IssueRefundTool(db, clock),
            new ChangePlanTool(db),
            new EscalateToHumanTool(db, clock),
        });
        var policy = new PolicyEngine(new EfPolicyFacts(db), options ?? new PolicyOptions(), clock);
        return new TestWorld
        {
            Connection = connection,
            Db = db,
            Clock = clock,
            Tools = registry,
            Policy = policy,
            Store = new EfActionStore(db),
        };
    }

    public AgentRunner CreateRunner(ILlmAdapter adapter) => new(adapter, Tools, Policy, Store, Clock);

    public ApprovalService CreateApprovalService() => new(Db, Tools, Policy, Store, Clock);

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        await Connection.DisposeAsync();
    }

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "eval", "scenarios")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repo root not found from test base directory.");
    }
}
