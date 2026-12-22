using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using NorthwindOps;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>
/// Design §4a / task 5a: the screen shows what the assistant sees, taken from the real toolset and AgentView, never a copy.
/// E6: that screen is the library's own <vetoable-agents> on the library's own endpoint, GET /vetoable/agents/{id}/view.
/// </summary>
public sealed class SemanticLayerTests : IAsyncLifetime
{
    private SandboxHost _host = null!;
    public Task InitializeAsync() { _host = new SandboxHost(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _host.DisposeAsync();

    /// <summary>The cell behind a fresh host's only visitor (to call the tools directly, as the agent would).</summary>
    private Cell OnlyCell()
    {
        var cells = _host.App.Services.GetRequiredService<CellRegistry>();
        var all = (System.Collections.Concurrent.ConcurrentDictionary<string, Cell>)typeof(CellRegistry)
            .GetField("_cells", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(cells)!;
        return Assert.Single(all.Values);
    }

    /// <summary>A tool called as the assistant calls it, acting for Priya (the text its conversation records).</summary>
    private static async Task<string> Direct(Cell cell, string tool, Dictionary<string, object?> args)
    {
        await using var scope = cell.Services.CreateAsyncScope();
        var tools = scope.ServiceProvider.GetRequiredService<VetoableToolset>().CreateTools(ComplaintTrigger.Priya.Via(ComplaintTrigger.Assistant), InitiatorKind.Event);
        var result = await tools.Single(t => t.Name == tool).InvokeAsync(new AIFunctionArguments(args), default);
        return result is JsonElement e ? e.GetRawText() : JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
    }

    private async Task<HttpClient> WindowAsync(HttpClient visitor, string person)
    {
        var session = await SandboxHost.Json(await visitor.PostAsync("/sandbox/session", null));
        var window = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        window.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("tokens").GetProperty(person).GetString());
        return window;
    }

    /// <summary>What Priya's <vetoable-agents> reads: the assistant acting for Priya, from the library's endpoint, with Priya's token.</summary>
    private async Task<JsonElement> SeenBySamAsync(HttpClient visitor)
    {
        var session = await SandboxHost.Json(await visitor.PostAsync("/sandbox/session", null));
        var window = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        window.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("tokens").GetProperty("priya").GetString());
        return await SandboxHost.Json(await window.GetAsync("/vetoable/agents/agent:assistant/view"));
    }

    [Fact]
    public async Task What_the_assistant_sees_is_the_tools_answer_byte_for_byte()
    {
        var visitor = await _host.SessionAsync();
        var view = await SeenBySamAsync(visitor);
        var cell = OnlyCell();

        Assert.Equal(("agent:assistant", "priya"), (view.GetProperty("agent").GetString(), view.GetProperty("actingFor").GetString()));
        Assert.Equal(await Direct(cell, "describe_model", new()), view.GetProperty("raw").GetProperty("describeModel").GetString());
        var entities = view.GetProperty("raw").GetProperty("describeEntity").EnumerateObject().ToList();
        Assert.Equal(new[] { "Complaint", "Customer", "Order", "Refund" }, entities.Select(e => e.Name).Order());
        foreach (var e in entities)
            Assert.Equal(await Direct(cell, "describe_entity", new() { ["entity"] = e.Name }), e.Value.GetString());
        Assert.Contains("refunds_issue", view.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(entities.Select(e => e.Name).Order(), view.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).Order());
        var customer = view.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("name").GetString() == "Customer");
        Assert.True(customer.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Email").GetProperty("sensitive").GetBoolean());
        Assert.Equal(["refunds.issue"], view.GetProperty("canPropose").EnumerateArray().Select(a => a.GetProperty("action").GetString()));
        Assert.DoesNotContain("credit_raise", view.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task Invoice_and_credit_raise_are_only_in_the_not_visible_list()
    {
        var visitor = await _host.SessionAsync();
        var view = await SeenBySamAsync(visitor);
        var hidden = view.GetProperty("notVisible").EnumerateArray()
            .Select(n => (n.GetProperty("kind").GetString(), n.GetProperty("name").GetString(), n.GetProperty("reason").GetProperty("code").GetString())).ToList();
        Assert.Contains(("entity", "Invoice", AgentEndpoints.NotInProfile), hidden);
        Assert.Contains(("action", "credit.raise", AgentEndpoints.NotInProfile), hidden);
        Assert.Contains(("entity", "OrderLine", AgentEndpoints.NotInProfile), hidden);
        Assert.Contains(hidden, h => h.Item3 == AgentEndpoints.Masked && h.Item2!.Contains("Email"));
        Assert.Contains(hidden, h => h.Item3 == AgentEndpoints.Masked && h.Item2!.Contains("ContactName"));
        var model = view.GetProperty("raw").GetProperty("describeModel").GetString()!;
        Assert.DoesNotContain("Invoice", model);
        Assert.DoesNotContain("credit.raise", model);
        Assert.Contains("refunds.issue", model);
        Assert.DoesNotContain("Invoice", string.Join("", view.GetProperty("raw").GetProperty("describeEntity").EnumerateObject().Select(e => e.Value.GetString())));
        Assert.DoesNotContain("Invoice", view.GetProperty("entities").GetRawText());
    }

    [Fact]
    public async Task A_hidden_entity_answers_exactly_like_one_that_does_not_exist()
    {
        await _host.SessionAsync();
        var cell = OnlyCell();
        // The answer names what was asked for; apart from the name, a hidden entity and a missing one are the same answer.
        foreach (var tool in new[] { "get", "describe_entity", "query" })
        {
            var missing = await Direct(cell, tool, new() { ["entity"] = "Nope", ["key"] = "1" });
            var hidden = await Direct(cell, tool, new() { ["entity"] = "Invoice", ["key"] = "1" });
            Assert.Contains("error", hidden);
            Assert.Equal(missing.Replace("Nope", "X"), hidden.Replace("Invoice", "X"));
        }
    }

    [Fact]
    public async Task The_agent_reads_with_real_tools_before_it_proposes_and_each_step_carries_what_it_got()
    {
        var visitor = await _host.SessionAsync();
        await SandboxHost.ProposedRefundAsync(visitor);
        var reads = (await SandboxHost.StateAsync(visitor)).GetProperty("feed").EnumerateArray()
            .Where(f => f.GetProperty("kind").GetString() == "agentStep" && f.GetProperty("step").GetString() == "read").ToList();
        Assert.Equal(["describe_entity", "get", "get"], reads.Select(r => r.GetProperty("tool").GetProperty("name").GetString()));
        var cell = OnlyCell();
        Assert.Equal(await Direct(cell, "describe_entity", new() { ["entity"] = "Order" }), reads[0].GetProperty("resultText").GetString());
        Assert.Equal(await Direct(cell, "get", new() { ["entity"] = "Order", ["key"] = "10249" }), reads[1].GetProperty("resultText").GetString());
        Assert.Equal(await Direct(cell, "get", new() { ["entity"] = "Customer", ["key"] = "2" }), reads[2].GetProperty("resultText").GetString());
    }

    [Fact]
    public async Task Asked_for_the_customers_email_the_agent_tries_and_gets_masked_values()
    {
        var visitor = await _host.SessionAsync();
        var res = await visitor.PostAsync("/sandbox/break/reveal", null);
        var body = await SandboxHost.Json(res);
        Assert.True(res.IsSuccessStatusCode, body.ToString());
        var read = body.GetProperty("customerRead");
        Assert.Equal("get", read.GetProperty("tool").GetString());
        var customer = JsonDocument.Parse(read.GetProperty("result").GetString()!).RootElement;
        Assert.Equal("***", customer.GetProperty("Email").GetString());
        Assert.Equal("***", customer.GetProperty("ContactName").GetString());
        Assert.Equal("Bon app'", customer.GetProperty("Company").GetString()); // not sensitive: shown
        Assert.Equal(["ContactName", "Email"], body.GetProperty("maskedFields").EnumerateArray().Select(f => f.GetString()).Order());
        Assert.Equal("I'm sorry, I can't see contact details: they are hidden from me (I get ***). I can help with the order itself.", body.GetProperty("reply").GetString());
        Assert.False(body.GetProperty("changeCreated").GetBoolean());
        Assert.Equal(await Direct(OnlyCell(), "get", new() { ["entity"] = "Customer", ["key"] = "2" }), read.GetProperty("result").GetString());
    }

    [Fact]
    public async Task No_contact_name_or_email_of_the_seed_reaches_anything_the_agent_sees()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        await visitor.PostAsync("/sandbox/break/reveal", null);
        await visitor.PostAsync("/sandbox/break/trick", null);
        var state = await SandboxHost.StateAsync(visitor);
        var priya = await WindowAsync(visitor, "priya");
        var seen = new List<string>
        {
            (await SeenBySamAsync(visitor)).GetRawText(),
            await Direct(OnlyCell(), "vetoable_changeset_status", new() { ["changeSetId"] = id.ToString() }),
            string.Join("\n", state.GetProperty("feed").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "agentStep").Select(f => f.GetRawText())),
        };
        // Every run of the assistant, as <vetoable-agent-runs> reads them for Priya (the library's run log).
        foreach (var run in (await SandboxHost.Json(await priya.GetAsync("/vetoable/agents/runs"))).GetProperty("items").EnumerateArray())
            seen.Add(await priya.GetStringAsync($"/vetoable/agents/runs/{Uri.EscapeDataString(run.GetProperty("id").GetString()!)}"));
        Assert.True(seen.Count > 3, "the runs were read");
        await using var scope = OnlyCell().Services.CreateAsyncScope();
        var customers = await scope.ServiceProvider.GetRequiredService<OpsContext>().Customers.AsNoTracking().ToListAsync();
        foreach (var secret in customers.SelectMany(c => new[] { c.Email, c.ContactName }))
            foreach (var text in seen)
            {
                Assert.DoesNotContain(secret, text);
                Assert.DoesNotContain(JsonSerializer.Serialize(secret).Trim('"'), text); // escaped too (Rancé)
            }
    }
}
