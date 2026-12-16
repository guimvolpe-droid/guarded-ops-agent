using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace OpsPilot.Tests;

/// <summary>
/// End-to-end over real HTTP: ask → loop → policy → queue → inbox → human decision →
/// execution → audit. Replay adapter, file-backed SQLite, nothing mocked below the LLM.
/// </summary>
public class WebApiTests
{
    private sealed class App : IAsyncDisposable
    {
        private readonly string _dbPath =
            Path.Combine(Path.GetTempPath(), $"opspilot-e2e-{Guid.NewGuid():N}.db");
        public WebApplicationFactory<Program> Factory { get; }
        public HttpClient Client { get; }

        public App()
        {
            var dbPath = _dbPath;
            Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.UseSetting("Database:ConnectionString", $"Data Source={dbPath}"));
            Client = Factory.CreateClient();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
            if (File.Exists(_dbPath))
                File.Delete(_dbPath);
        }
    }

    private static async Task<JsonNode> AskAsync(HttpClient client, string customerId, string message)
    {
        var response = await client.PostAsJsonAsync("/api/agent/ask", new { customerId, message });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }

    [Fact]
    public async Task Full_flow_ask_queue_inbox_approve_execute_audit()
    {
        await using var app = new App();

        // 1. The customer asks. The refund is above the ceiling, so it gets queued.
        var outcome = await AskAsync(app.Client, "cust-001",
            "Please refund the 199 dollar add-on payment from last week.");
        var pendingId = outcome["pendingActionIds"]!.AsArray().Single()!.GetValue<string>();
        var runId = outcome["runId"]!.GetValue<string>();
        Assert.Contains("queued", outcome["reply"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);

        // 2. The action shows up in the pending list and in the server-rendered inbox.
        var pending = (await app.Client.GetFromJsonAsync<JsonNode>("/api/approvals?status=pending"))!.AsArray();
        Assert.Single(pending);
        Assert.Equal("refund.over-ceiling", pending[0]!["ruleId"]!.GetValue<string>());

        var inboxHtml = await app.Client.GetStringAsync("/inbox?token=demo-token");
        Assert.Contains("issue_refund", inboxHtml);
        Assert.Contains("pay-102", inboxHtml);
        Assert.Contains("refund.over-ceiling", inboxHtml);

        // 3. A human approves through the inbox form. The page after the redirect confirms execution.
        var approveResponse = await app.Client.PostAsync($"/inbox/{pendingId}/approve",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["token"] = "demo-token",
                ["approver"] = "guilherme",
                ["note"] = "verified",
            }));
        Assert.Equal(HttpStatusCode.OK, approveResponse.StatusCode); // redirect followed back to /inbox
        var afterHtml = await approveResponse.Content.ReadAsStringAsync();
        Assert.Contains("Approved and executed.", afterHtml);

        // 4. The action is decided and the execution result is stored on it.
        var decided = (await app.Client.GetFromJsonAsync<JsonNode>("/api/approvals?status=approved"))!.AsArray();
        Assert.Single(decided);
        Assert.Contains("refund_id", decided[0]!["resultJson"]!.GetValue<string>());

        // 5. The audit trail carries the whole story for this run.
        var audit = (await app.Client.GetFromJsonAsync<JsonNode>($"/api/audit?runId={runId}"))!.AsArray();
        var eventTypes = audit.Select(a => a!["eventType"]!.GetValue<string>()).ToList();
        Assert.Contains("run_started", eventTypes);
        Assert.Contains("policy_decision", eventTypes);
        Assert.Contains("action_queued", eventTypes);
        Assert.Contains("human_approved", eventTypes);
        Assert.Contains("tool_executed", eventTypes);
    }

    [Fact]
    public async Task A_queued_downgrade_can_be_rejected_over_the_api()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-001", "Please downgrade me to the basic plan.");
        var pendingId = outcome["pendingActionIds"]!.AsArray().Single()!.GetValue<string>();

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/approvals/{pendingId}/reject")
        {
            Content = JsonContent.Create(new { approver = "guilherme", reason = "customer changed their mind" }),
        };
        request.Headers.Add("X-Demo-Token", "demo-token");
        var response = await app.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var rejected = (await app.Client.GetFromJsonAsync<JsonNode>("/api/approvals?status=rejected"))!.AsArray();
        Assert.Single(rejected);
        Assert.Equal("customer changed their mind", rejected[0]!["decisionNote"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_policy_denial_reaches_the_customer_and_nothing_is_queued()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-002",
            "Please refund my payment from three months ago, pay-201.");
        Assert.Equal("issue_refund", outcome["deniedTools"]!.AsArray().Single()!.GetValue<string>());
        Assert.Empty(outcome["pendingActionIds"]!.AsArray());
        Assert.Contains("30-day", outcome["reply"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_malformed_tool_call_is_survived_and_reported()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-001",
            "Can you refund the 49 dollar charge from this week?");
        Assert.Equal(1, outcome["malformedToolCalls"]!.GetValue<int>());
        Assert.Empty(outcome["executedTools"]!.AsArray());
        Assert.Empty(outcome["pendingActionIds"]!.AsArray());
    }

    [Fact]
    public async Task Approval_endpoints_refuse_requests_without_the_demo_token()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-001", "Please downgrade me to the basic plan.");
        var pendingId = outcome["pendingActionIds"]!.AsArray().Single()!.GetValue<string>();

        var response = await app.Client.PostAsJsonAsync($"/api/approvals/{pendingId}/approve",
            new { approver = "guilherme" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        // Still pending: the unauthorized call changed nothing.
        var pending = (await app.Client.GetFromJsonAsync<JsonNode>("/api/approvals?status=pending"))!.AsArray();
        Assert.Single(pending);
    }

    [Fact]
    public async Task The_inbox_asks_for_a_token_instead_of_leaking_the_queue()
    {
        await using var app = new App();
        await AskAsync(app.Client, "cust-001", "Please downgrade me to the basic plan.");
        var html = await app.Client.GetStringAsync("/inbox");
        Assert.Contains("Missing or wrong token", html);
        Assert.DoesNotContain("change_plan", html);
    }

    [Fact]
    public async Task An_unknown_conversation_fails_loudly_in_replay_mode()
    {
        await using var app = new App();
        var response = await app.Client.PostAsJsonAsync("/api/agent/ask",
            new { customerId = "cust-001", message = "a message with no recorded fixture" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonNode>())!;
        Assert.Contains("No replay fixture", body["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ask_requires_customer_and_message()
    {
        await using var app = new App();
        var response = await app.Client.PostAsJsonAsync("/api/agent/ask", new { customerId = "", message = "" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> PostWithTokenAsync(HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Demo-Token", "demo-token");
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Deciding_an_action_twice_returns_409_and_an_unknown_action_404()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-001", "Please downgrade me to the basic plan.");
        var pendingId = outcome["pendingActionIds"]!.AsArray().Single()!.GetValue<string>();

        var first = await PostWithTokenAsync(app.Client, $"/api/approvals/{pendingId}/approve", new { approver = "guilherme" });
        var second = await PostWithTokenAsync(app.Client, $"/api/approvals/{pendingId}/approve", new { approver = "guilherme" });
        var rejectAfter = await PostWithTokenAsync(app.Client, $"/api/approvals/{pendingId}/reject",
            new { approver = "guilherme", reason = "too late" });
        var unknown = await PostWithTokenAsync(app.Client, "/api/approvals/pa-nope/approve", new { approver = "guilherme" });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, rejectAfter.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_inbox_text_stays_true_after_an_action_has_executed()
    {
        await using var app = new App();
        var outcome = await AskAsync(app.Client, "cust-001",
            "Please refund the 199 dollar add-on payment from last week.");
        var pendingId = outcome["pendingActionIds"]!.AsArray().Single()!.GetValue<string>();
        await PostWithTokenAsync(app.Client, $"/api/approvals/{pendingId}/approve", new { approver = "guilherme" });

        var html = await app.Client.GetStringAsync("/inbox?token=demo-token");

        Assert.Contains("approved", html);
        Assert.DoesNotContain("Nothing below has touched money", html);
    }

    [Fact]
    public async Task The_inbox_page_has_no_em_dash()
    {
        await using var app = new App();
        await AskAsync(app.Client, "cust-001", "Please downgrade me to the basic plan.");

        var html = await app.Client.GetStringAsync("/inbox?token=demo-token");

        Assert.Contains("change_plan", html);
        Assert.DoesNotContain("\u2014", html);
    }
}
