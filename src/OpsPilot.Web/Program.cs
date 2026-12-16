using Microsoft.EntityFrameworkCore;
using OpsPilot.Core.Agent;
using OpsPilot.Core.Model;
using OpsPilot.Core.Policy;
using OpsPilot.Core.Ports;
using OpsPilot.Core.Tools;
using OpsPilot.Infrastructure;
using OpsPilot.Infrastructure.Llm;
using OpsPilot.Infrastructure.Persistence;
using OpsPilot.Infrastructure.Tools;
using OpsPilot.Web;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var provider = config["Database:Provider"] ?? "sqlite";
var connectionString = config["Database:ConnectionString"] ?? "Data Source=ops.db";
builder.Services.AddDbContext<OpsDbContext>(options =>
{
    // SQLite by default. Database:Provider=postgres switches to PostgreSQL without touching Core.
    if (provider.Equals("postgres", StringComparison.OrdinalIgnoreCase))
        options.UseNpgsql(connectionString);
    else
        options.UseSqlite(connectionString);
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PolicyOptions>();

builder.Services.AddScoped<IAgentTool, LookupCustomerTool>();
builder.Services.AddScoped<IAgentTool, IssueRefundTool>();
builder.Services.AddScoped<IAgentTool, ChangePlanTool>();
builder.Services.AddScoped<IAgentTool, EscalateToHumanTool>();
builder.Services.AddScoped<ToolRegistry>();
builder.Services.AddScoped<IPolicyFacts, EfPolicyFacts>();
builder.Services.AddScoped<IPolicyEngine, PolicyEngine>();
builder.Services.AddScoped<IActionStore, EfActionStore>();
builder.Services.AddScoped<AgentRunner>();
builder.Services.AddScoped<ApprovalService>();

var adapterName = config["Llm:Adapter"] ?? "replay";
switch (adapterName)
{
    case "workers-ai":
        builder.Services.AddHttpClient();
        builder.Services.AddScoped<ILlmAdapter>(sp => new WorkersAiAdapter(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("workers-ai"),
            Environment.GetEnvironmentVariable("CF_ACCOUNT_ID")
                ?? throw new InvalidOperationException("CF_ACCOUNT_ID is required for the workers-ai adapter."),
            Environment.GetEnvironmentVariable("CF_API_TOKEN")
                ?? throw new InvalidOperationException("CF_API_TOKEN is required for the workers-ai adapter."),
            config["Llm:Model"]));
        break;
    case "anthropic":
        // Singleton so one SDK client (and its HTTP connections) is reused and disposed at shutdown.
        builder.Services.AddSingleton<ILlmAdapter>(_ => new AnthropicAdapter(config["Llm:Model"]));
        break;
    default:
        builder.Services.AddSingleton<ILlmAdapter>(_ =>
            new ReplayAdapter(FixtureLocator.Resolve(config["Llm:FixturesDir"])));
        break;
}

const int MaxAuditEventsReturned = 500;
const int RecentDecisionsShown = 10;

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OpsDbContext>();
    db.Database.EnsureCreated();
    SeedData.Apply(db, scope.ServiceProvider.GetRequiredService<TimeProvider>());
}

// Demo-only shared token, checked by the approve, reject and inbox endpoints. It is read
// from the X-Demo-Token header, the query string (so the inbox link works) or a form
// field, and compared in constant time. A real deployment would put OAuth2/OIDC here.
var demoToken = config["Demo:Token"] ?? "demo-token";
async Task<bool> IsAuthorizedAsync(HttpRequest request, CancellationToken ct)
{
    var provided = request.Headers["X-Demo-Token"].FirstOrDefault()
        ?? request.Query["token"].FirstOrDefault()
        ?? (request.HasFormContentType ? (await request.ReadFormAsync(ct))["token"].FirstOrDefault() : null);
    return DemoToken.Matches(provided, demoToken);
}

app.MapGet("/", () => Results.Redirect("/inbox"));

app.MapPost("/api/agent/ask", async (AskRequest ask, AgentRunner runner, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(ask.CustomerId) || string.IsNullOrWhiteSpace(ask.Message))
        return Results.BadRequest(new { error = "customerId and message are required." });
    try
    {
        var outcome = await runner.RunAsync(ask.CustomerId, ask.Message, ct);
        return Results.Ok(outcome);
    }
    catch (ReplayFixtureMissingException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

app.MapGet("/api/approvals", async (string? status, ApprovalService approvals, CancellationToken ct) =>
    Results.Ok(await approvals.ListAsync(status, ct)));

app.MapPost("/api/approvals/{id}/approve", async (
    string id, DecisionRequest decision, HttpRequest request, ApprovalService approvals, CancellationToken ct) =>
{
    if (!await IsAuthorizedAsync(request, ct))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(decision.Approver))
        return Results.BadRequest(new { error = "approver is required." });
    return ToHttpResult(await approvals.ApproveAsync(id, decision.Approver, decision.Note, ct));
});

app.MapPost("/api/approvals/{id}/reject", async (
    string id, DecisionRequest decision, HttpRequest request, ApprovalService approvals, CancellationToken ct) =>
{
    if (!await IsAuthorizedAsync(request, ct))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(decision.Approver) || string.IsNullOrWhiteSpace(decision.Reason))
        return Results.BadRequest(new { error = "approver and reason are required." });
    return ToHttpResult(await approvals.RejectAsync(id, decision.Approver, decision.Reason, ct));
});

app.MapGet("/api/audit", async (string? runId, OpsDbContext db, CancellationToken ct) =>
{
    var query = db.AuditEvents.AsNoTracking().OrderBy(a => a.Id).AsQueryable();
    if (runId is not null)
        query = query.Where(a => a.RunId == runId);
    return Results.Ok(await query.Take(MaxAuditEventsReturned).ToListAsync(ct));
});

// The one-page approval inbox: server-rendered, no scripts, forms only.
app.MapGet("/inbox", async (HttpRequest request, ApprovalService approvals, string? message, CancellationToken ct) =>
{
    if (!await IsAuthorizedAsync(request, ct))
        return Results.Content(InboxPage.RenderUnauthorized(), "text/html");
    var pending = await approvals.ListAsync(PendingActionStatus.Pending, ct);
    var decided = (await approvals.ListAsync(ct: ct))
        .Where(a => a.Status != PendingActionStatus.Pending)
        .Take(RecentDecisionsShown)
        .ToList();
    var token = request.Query["token"].FirstOrDefault() ?? "";
    return Results.Content(InboxPage.Render(pending, decided, token, message), "text/html");
});

app.MapPost("/inbox/{id}/approve", async (string id, HttpRequest request, ApprovalService approvals, CancellationToken ct) =>
{
    if (!await IsAuthorizedAsync(request, ct))
        return Results.Unauthorized();
    var form = await request.ReadFormAsync(ct);
    var approver = form["approver"].FirstOrDefault() ?? "";
    var result = string.IsNullOrWhiteSpace(approver)
        ? new ApprovalResult(ApprovalStatus.Invalid, "Approver name is required.")
        : await approvals.ApproveAsync(id, approver, form["note"].FirstOrDefault(), ct);
    var token = form["token"].FirstOrDefault() ?? "";
    return Results.Redirect($"/inbox?token={Uri.EscapeDataString(token)}&message={Uri.EscapeDataString(result.Message)}");
});

app.MapPost("/inbox/{id}/reject", async (string id, HttpRequest request, ApprovalService approvals, CancellationToken ct) =>
{
    if (!await IsAuthorizedAsync(request, ct))
        return Results.Unauthorized();
    var form = await request.ReadFormAsync(ct);
    var approver = form["approver"].FirstOrDefault() ?? "";
    var reason = form["reason"].FirstOrDefault() ?? "";
    var result = string.IsNullOrWhiteSpace(approver)
        ? new ApprovalResult(ApprovalStatus.Invalid, "Approver name is required.")
        : await approvals.RejectAsync(id, approver, reason, ct);
    var token = form["token"].FirstOrDefault() ?? "";
    return Results.Redirect($"/inbox?token={Uri.EscapeDataString(token)}&message={Uri.EscapeDataString(result.Message)}");
});

app.Run();

static IResult ToHttpResult(ApprovalResult result) => result.Status switch
{
    ApprovalStatus.NotFound => Results.NotFound(result),
    ApprovalStatus.AlreadyDecided or ApprovalStatus.PolicyRejected => Results.Conflict(result),
    ApprovalStatus.Invalid => Results.BadRequest(result),
    ApprovalStatus.ToolUnavailable => Results.Json(result, statusCode: StatusCodes.Status500InternalServerError),
    _ => Results.Ok(result),
};

public partial class Program { }
