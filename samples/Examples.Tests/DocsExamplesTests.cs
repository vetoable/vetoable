extern alias auditandtakeback;
extern alias dryrun;
extern alias humanapproval;
extern alias mcpserver;
extern alias package;
extern alias rights;
extern alias sideeffects;
extern alias twopersonapproval;

using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Examples.Tests;

/// <summary>
/// Each docs page with a complete example, run: the app is the one under samples/Examples, started from its own Program.cs,
/// and the commands and answers are the page's own (<see cref="DocScript"/>). What a page says in prose between the commands
/// ("nothing was sent", "the console opens") is asserted next to the command it follows.
/// </summary>
public class DocsExamplesTests
{
    private const string SideEffects = "docs/recipes/side-effects.md";
    private const string HumanApproval = "docs/questions/human-approval-for-ai-agent-database-writes-in-dotnet.md";
    private const string DryRun = "docs/questions/dry-run-preview-ef-core-change-before-savechanges.md";
    private const string AuditAndTakeBack = "docs/questions/audit-log-and-undo-for-ai-agent-changes.md";
    private const string McpServer = "docs/questions/mcp-server-for-ef-core-app-with-approval.md";
    private const string TwoPersonApproval = "docs/questions/two-person-approval-maker-checker-aspnet-core.md";
    private const string Rights = "docs/who-can-do-what.md";
    private const string Package = "docs/extending.md";
    private const string AppOutbox = "docs/recipes/app-outbox.md";

    /// <summary>A page that names an example and is not run here would show commands nobody checks.</summary>
    [Fact]
    public void Every_page_that_names_an_example_is_run_by_a_test_here()
    {
        string[] run = [SideEffects, HumanApproval, DryRun, AuditAndTakeBack, McpServer, TwoPersonApproval, Rights, Package, AppOutbox];
        Assert.Equal(run.Order(StringComparer.Ordinal), DocScript.PagesWithExamples());
        foreach (var doc in run) // and each names its own app, by a link that leads to it from where the page is
        {
            var up = string.Concat(Enumerable.Repeat("../", doc.Count(c => c == '/')));
            Assert.Contains($"[`{DocScript.ExampleOf(doc)}`]({up}{DocScript.ExampleOf(doc)})", DocScript.Read(doc));
        }
    }

    /// <summary>"http://localhost:5178/trial/{name} signs them in and opens the console": the cookie, the redirect and the page.</summary>
    private static async Task ConsoleOpensFor<TProgram>(ExampleApp<TProgram> app, string who) where TProgram : class
    {
        var browser = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = true, HandleCookies = true });
        var page = await browser.GetAsync($"/trial/{who}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("/vetoable", page.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains("<vetoable-console", await page.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Side_effects_are_planned_in_the_dry_run_and_delivered_after_the_apply_commits()
    {
        var file = Path.Combine(Directory.GetCurrentDirectory(), "price-changes.txt"); // the example writes it where it runs
        File.Delete(file);
        try
        {
            await using var app = new ExampleApp<sideeffects::Program>();
            string[] delivered = ["EMAIL ", "PRICING SERVICE received", "JOB rebuild search index"];
            var answers = await DocScript.RunAsync(SideEffects, app.CreateClient(), async (command, answer) =>
            {
                if (command == 1) // "Nothing was sent: the app's log has no EMAIL, PRICING SERVICE or JOB line, and there is no file price-changes.txt."
                {
                    await Task.Delay(500); // several rounds of the delivery (50 ms each here)
                    Assert.DoesNotContain(app.Log, l => delivered.Any(l.Contains));
                    Assert.False(File.Exists(file));
                }
                if (command == 2) Assert.False(File.Exists(file)); // one approval of two: not applied yet
            });
            Assert.Equal(4, answers.Count);

            // "Within about 2 seconds ... the app's log has the three deliveries": the three lines the page shows, with this suggestion's id.
            var id = System.Text.Json.JsonDocument.Parse(answers[0]).RootElement.GetProperty("id").GetGuid().ToString("N");
            var shown = DocScript.LogLines(SideEffects);
            Assert.Equal(3, shown.Count);
            for (var i = 0; i < 3; i++)
            {
                var line = await app.LoggedAsync(delivered[i]);
                Assert.True(DocScript.Shows(line, shown[i]), $"the page shows\n  {shown[i]}\nbut the log says\n  {line}");
                if (i < 2) Assert.Contains($"{id}:{i}", line); // "<id> is the suggestion's id without its dashes"
            }
            Assert.Equal(1, app.Log.Count(l => l.Contains("EMAIL "))); // delivered once

            // "price-changes.txt now has the line Mug: 12, written at apply, once": the sweeper looks every 50 ms here, and still does not
            // start a second run beside the approving request (ADR 0032). Before, this file often had the line twice.
            await Task.Delay(300); // several rounds of the sweeper after the apply
            Assert.Equal(["Mug: 12"], await File.ReadAllLinesAsync(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task An_assistant_suggests_and_a_person_approves()
    {
        await using var app = new ExampleApp<humanapproval::Program>();
        var answers = await DocScript.RunAsync(HumanApproval, app.CreateClient());
        Assert.Equal(8, answers.Count);
        await ConsoleOpensFor(app, "marcus");
    }

    [Fact]
    public async Task A_preview_shows_what_a_method_would_write_and_stores_nothing()
    {
        await using var app = new ExampleApp<dryrun::Program>();
        var answers = await DocScript.RunAsync(DryRun, app.CreateClient());
        Assert.Equal(6, answers.Count);
        // Without a sign-in the preview answers 401: it runs with a person's rights.
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/preview/discount?percent=10")).StatusCode);
    }

    [Fact]
    public async Task The_log_is_read_checked_and_exported_and_a_change_is_taken_back()
    {
        await using var app = new ExampleApp<auditandtakeback::Program>();
        var answers = await DocScript.RunAsync(AuditAndTakeBack, app.CreateClient());
        Assert.Equal(19, answers.Count);
    }

    [Fact]
    public async Task An_agent_over_MCP_suggests_and_people_approve()
    {
        await using var app = new ExampleApp<mcpserver::Program>();
        var answers = await DocScript.RunAsync(McpServer, app.CreateClient());
        Assert.Equal(9, answers.Count);
        await ConsoleOpensFor(app, "marcus");
    }

    /// <summary>"An MCP client does the same": the SDK's own client, signed in as Priya, sees the tools the page lists and no tool that decides.</summary>
    [Fact]
    public async Task A_real_MCP_client_gets_the_tools_the_page_lists_and_none_that_approves()
    {
        await using var app = new ExampleApp<mcpserver::Program>();
        var http = app.CreateClient();
        http.DefaultRequestHeaders.Add("X-Trial-User", "priya");
        await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http, ownsHttpClient: false));

        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["catalog_price", "describe_entity", "describe_model", "get", "query", "vetoable_changeset_status"], tools);

        var result = await mcp.CallToolAsync("catalog_price", new Dictionary<string, object?> { ["productId"] = 2, ["price"] = 45 });
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));
        Assert.Contains("\"status\": \"Pending\"", text);
        Assert.Contains("Waiting for human approval. You cannot approve it.", text);
    }

    [Fact]
    public async Task Rights_come_from_the_apps_own_table()
    {
        await using var app = new ExampleApp<rights::Program>();
        var answers = await DocScript.RunAsync(Rights, app.CreateClient());
        Assert.Equal(8, answers.Count);
        await ConsoleOpensFor(app, "marcus");
    }

    [Fact]
    public async Task Two_different_people_approve_and_the_asker_never_does()
    {
        await using var app = new ExampleApp<twopersonapproval::Program>();
        var answers = await DocScript.RunAsync(TwoPersonApproval, app.CreateClient());
        Assert.Equal(11, answers.Count);
        await ConsoleOpensFor(app, "marcus");
    }
}
