using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpsPilot.Core.Model;

namespace OpsPilot.Web;

/// <summary>The single server-rendered page: pending actions with approve/reject forms.</summary>
public static class InboxPage
{
    public static string RenderUnauthorized() =>
        RenderLayout("<p class=\"empty\">Missing or wrong token. Open <code>/inbox?token=&lt;your demo token&gt;</code>.</p>");

    public static string Render(
        IReadOnlyList<PendingAction> pending,
        IReadOnlyList<PendingAction> decided,
        string token,
        string? flash)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(flash))
            sb.Append($"<p class=\"flash\">{HtmlEncode(flash)}</p>");

        sb.Append($"<h2>Pending approval <span class=\"count\">{pending.Count}</span></h2>");
        if (pending.Count == 0)
        {
            sb.Append("<p class=\"empty\">Nothing waiting for a decision.</p>");
        }
        foreach (var action in pending)
        {
            sb.Append($"""
                <div class="card">
                  <div class="head">
                    <span class="tool">{HtmlEncode(action.ToolName)}</span>
                    <span class="customer">{HtmlEncode(action.CustomerId)}</span>
                    <span class="when">{action.CreatedAt:yyyy-MM-dd HH:mm} UTC</span>
                  </div>
                  <pre class="args">{HtmlEncode(PrettyJson(action.ArgumentsJson))}</pre>
                  <p class="reason"><strong>{HtmlEncode(action.RuleId)}</strong>: {HtmlEncode(action.Reason)}</p>
                  <div class="forms">
                    <form method="post" action="/inbox/{HtmlEncode(action.Id)}/approve">
                      <input type="hidden" name="token" value="{HtmlEncode(token)}">
                      <input name="approver" placeholder="your name" required>
                      <input name="note" placeholder="note (optional)">
                      <button class="approve">Approve</button>
                    </form>
                    <form method="post" action="/inbox/{HtmlEncode(action.Id)}/reject">
                      <input type="hidden" name="token" value="{HtmlEncode(token)}">
                      <input name="approver" placeholder="your name" required>
                      <input name="reason" placeholder="reason (required)" required>
                      <button class="reject">Reject</button>
                    </form>
                  </div>
                </div>
                """);
        }

        if (decided.Count > 0)
        {
            sb.Append("<h2>Recently decided</h2><table><tr><th>Tool</th><th>Customer</th><th>Status</th><th>By</th><th>Note</th></tr>");
            foreach (var action in decided)
            {
                sb.Append(
                    $"<tr><td>{HtmlEncode(action.ToolName)}</td><td>{HtmlEncode(action.CustomerId)}</td>" +
                    $"<td class=\"st-{HtmlEncode(action.Status)}\">{HtmlEncode(action.Status)}</td>" +
                    $"<td>{HtmlEncode(action.DecidedBy ?? "")}</td><td>{HtmlEncode(action.DecisionNote ?? "")}</td></tr>");
            }
            sb.Append("</table>");
        }

        return RenderLayout(sb.ToString());
    }

    private static string PrettyJson(string json)
    {
        try
        {
            return JsonNode.Parse(json)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string HtmlEncode(string value) => WebUtility.HtmlEncode(value);

    private static string RenderLayout(string body) => $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>OpsPilot approval inbox</title>
        <style>
          :root { color-scheme: light; }
          body { font-family: ui-sans-serif, system-ui, sans-serif; max-width: 880px;
                 margin: 2rem auto; padding: 0 1rem; color: #1a202c; background: #f7f8fa; }
          h1 { font-size: 1.3rem; } h2 { font-size: 1.05rem; margin-top: 2rem; }
          .count { background: #d97706; color: #fff; border-radius: 999px; padding: 0 .55em; font-size: .85em; }
          .card { background: #fff; border: 1px solid #e2e8f0; border-radius: 8px;
                  padding: 1rem 1.2rem; margin: .8rem 0; box-shadow: 0 1px 2px rgb(0 0 0 / .04); }
          .head { display: flex; gap: 1rem; align-items: baseline; }
          .tool { font-weight: 700; font-family: ui-monospace, monospace; }
          .customer { color: #4a5568; } .when { margin-left: auto; color: #718096; font-size: .85em; }
          .args { background: #f1f5f9; border-radius: 6px; padding: .6rem .8rem; font-size: .85em; overflow-x: auto; }
          .reason { color: #7b341e; font-size: .92em; }
          .forms { display: flex; gap: 1.5rem; flex-wrap: wrap; }
          form { display: flex; gap: .5rem; align-items: center; }
          input { border: 1px solid #cbd5e0; border-radius: 6px; padding: .4rem .6rem; font-size: .9em; }
          button { border: 0; border-radius: 6px; padding: .45rem .9rem; font-weight: 600; cursor: pointer; }
          .approve { background: #276749; color: #fff; } .reject { background: #9b2c2c; color: #fff; }
          .flash { background: #ebf8ff; border: 1px solid #90cdf4; border-radius: 6px; padding: .6rem .9rem; }
          .empty { color: #718096; }
          table { border-collapse: collapse; width: 100%; background: #fff; }
          th, td { border: 1px solid #e2e8f0; padding: .45rem .6rem; text-align: left; font-size: .9em; }
          .st-approved { color: #276749; } .st-rejected { color: #9b2c2c; }
        </style>
        </head>
        <body>
        <h1>OpsPilot approval inbox</h1>
        <p>Pending actions were proposed by the agent and held by policy. None of them has run yet. An approved action runs at the moment it is approved.</p>
        {{body}}
        </body>
        </html>
        """;
}
