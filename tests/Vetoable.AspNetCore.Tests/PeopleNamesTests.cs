using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §11: "Asked by Sam" - people by name from the host's IVetoablePeople, else the id.</summary>
public class PeopleNamesTests
{
    private sealed class Staff : IVetoablePeople
    {
        public Task<string?> NameAsync(Principal person, CancellationToken ct) =>
            Task.FromResult<string?>(person.Id switch { "jordan" => "Jordan Ellis", "priya" => "Priya Shah", _ => null });
    }

    private static async Task<JsonElement> ProposeAndApprove(WebShop shop)
    {
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" });
        var cs = await shop.Services.GetRequiredService<ChangeSetService>()
            .ProposeAsync(call, Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), InitiatorKind.Agent);
        return (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"/vetoable/changesets/{cs.Id}/approve", new { })).Body;
    }

    [Fact]
    public async Task People_are_named_by_the_hosts_source_and_the_agent_is_said_apart()
    {
        await using var shop = new WebShop(b => b.Services.AddSingleton<IVetoablePeople, Staff>());
        var cs = await ProposeAndApprove(shop);
        Assert.Equal(("Jordan Ellis", "Refunds", "agent:refunds"), (cs.GetProperty("authorName").GetString(), cs.GetProperty("authorAgent").GetString(),
            cs.GetProperty("authorAgentId").GetString())); // no profile name: one made from the id (ADR 0016 §18)
        Assert.Equal("Priya Shah", cs.GetProperty("decisions")[0].GetProperty("approverName").GetString());
        Assert.Equal("jordan via agent:refunds", cs.GetProperty("author").GetString()); // the audit's own words stay
        var listed = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/changesets")).Body.GetProperty("items")[0];
        Assert.Equal("Jordan Ellis", listed.GetProperty("authorName").GetString()); // lists too: a name is no secret of the rows
        Assert.Equal("Priya Shah", (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("me").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Without_a_name_the_id_stands()
    {
        await using var shop = new WebShop();
        var cs = await ProposeAndApprove(shop);
        Assert.Equal(("jordan", "priya"), (cs.GetProperty("authorName").GetString(), cs.GetProperty("decisions")[0].GetProperty("approverName").GetString()));
    }

    /// <summary>The host's source of names is down: every question throws, and it counts how often it was asked.</summary>
    private sealed class Down : IVetoablePeople
    {
        public int Asked;
        public Task<string?> NameAsync(Principal person, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            throw new InvalidOperationException("the user service is down");
        }
    }

    [Fact]
    public async Task A_hosts_source_that_throws_breaks_no_answer_the_id_stands_and_the_log_says_it_once()
    {
        var (down, log) = (new Down(), new EventsTenantTests.LogLines());
        await using var shop = new WebShop(b =>
        {
            b.Services.AddSingleton<IVetoablePeople>(down);
            b.Logging.AddProvider(log);
            b.Configuration["Vetoable:SettingsViewers"] = "priya,jordan";
        });
        var cs = await ProposeAndApprove(shop); // 200 with a body, not 500
        Assert.Equal(("jordan", "priya"), (cs.GetProperty("authorName").GetString(), cs.GetProperty("decisions")[0].GetProperty("approverName").GetString()));
        var priya = shop.Http(shop.Token("priya"));
        Assert.Equal("jordan", (await priya.Send(HttpMethod.Get, "/vetoable/changesets")).Body.GetProperty("items")[0].GetProperty("authorName").GetString());
        Assert.Equal("priya", (await priya.Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("me").GetProperty("name").GetString());
        var audit = (await priya.Send(HttpMethod.Get, $"/vetoable/audit?changeSet={cs.GetProperty("id").GetString()}")).Body.GetProperty("items");
        Assert.All(audit.EnumerateArray().Where(e => e.GetProperty("event").GetString() == "Proposed"), e => Assert.Equal("jordan", e.GetProperty("actorName").GetString()));

        var asked = down.Asked;
        var viewers = (await priya.Send(HttpMethod.Get, "/vetoable/settings")).Body.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray()).Single(i => i.GetProperty("id").GetString() == "visibility.settingsViewers");
        Assert.Equal(["jordan", "priya"], viewers.GetProperty("values").EnumerateArray().Select(v => v.GetString())); // the settings page's lists too
        Assert.True(down.Asked > asked); // it was asked, and it threw

        List<string> said;
        lock (log.Lines) said = log.Lines.Where(l => l.Contains("IVetoablePeople", StringComparison.Ordinal)).ToList();
        Assert.StartsWith("Warning: IVetoablePeople.NameAsync threw (InvalidOperationException)", Assert.Single(said)); // once, not on every row
    }

    [Fact]
    public async Task The_audit_the_agents_runs_and_its_view_name_people_and_the_agent()
    {
        await using var shop = new WebShop(b => { b.Services.AddSingleton<IVetoablePeople, Staff>(); b.Configuration["Vetoable:AgentOperators"] = "priya"; });
        var cs = await ProposeAndApprove(shop);
        var id = cs.GetProperty("id").GetString();
        var audit = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"/vetoable/audit?changeSet={id}")).Body.GetProperty("items").EnumerateArray().ToList();
        var asked = audit.Single(e => e.GetProperty("event").GetString() == "Proposed");
        Assert.Equal(("jordan via agent:refunds", "Jordan Ellis", "Refunds"),
            (asked.GetProperty("actor").GetString(), asked.GetProperty("actorName").GetString(), asked.GetProperty("actorAgent").GetString()));
        var approved = audit.Single(e => e.GetProperty("event").GetString() is "Approved" or "ApprovalAdded");
        Assert.Equal(("Priya Shah", JsonValueKind.Null), (approved.GetProperty("actorName").GetString(), approved.GetProperty("actorAgent").ValueKind));
        Assert.Equal(asked.GetProperty("hash").GetString(), AuditChain.Hash(asked.GetProperty("prevHash").GetString()!, asked.GetProperty("seq").GetInt64(), // names are not hashed
            new AuditDraft(asked.GetProperty("changeSetId").GetGuid(), "Proposed", "jordan via agent:refunds", asked.GetProperty("atUtc").GetDateTimeOffset(), asked.GetProperty("payloadJson").GetString()!)));

        await AgentRunTests.Seed(shop, "run-1", Principal.Human("jordan").Via(Principal.Agent("agent:refunds")), Guid.Parse(id!));
        var run = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/agents/runs")).Body.GetProperty("items")[0];
        Assert.Equal(("Refunds", "Jordan Ellis"), (run.GetProperty("agentName").GetString(), run.GetProperty("actingForName").GetString()));
        var one = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/agents/runs/run-1")).Body.GetProperty("run");
        Assert.Equal("Jordan Ellis", one.GetProperty("actingForName").GetString());

        var view = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/agents/agent:refunds/view?for=me")).Body;
        Assert.Equal(("Refunds", "Jordan Ellis"), (view.GetProperty("agentName").GetString(), view.GetProperty("actingForName").GetString()));
    }

    [Fact]
    public void An_agent_is_named_by_its_profile_else_by_its_id()
    {
        var profiles = new AgentProfiles().Add("agent:assistant", ["refunds.issue"], name: "Northwind Assistant").Add("agent:refund-bot", []);
        Assert.Equal(("Northwind Assistant", "Refund bot", "Stranger"), (profiles.NameOf("agent:assistant"), profiles.NameOf("agent:refund-bot"), profiles.NameOf("agent:stranger")));
        Assert.Equal(("sam", "agent:assistant"), AuditNames.Split("sam via agent:assistant"));
        Assert.Equal(("priya", (string?)null), AuditNames.Split("priya"));
    }
}
