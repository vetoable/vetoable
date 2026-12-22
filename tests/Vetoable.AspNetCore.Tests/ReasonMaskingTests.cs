using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Charges an order; refuses when the order is blocked, naming the customer (the app's own words).</summary>
public sealed class ChargeService(ShopDb db)
{
    [AgentAction("orders.charge")]
    public async Task Charge(int orderId, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        if (order.Status == "Blocked") throw new BusinessRuleException($"Customer {order.Customer} has no credit");
        order.Paid += 1m;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0016 §14: reasons are free text and go through the value safety net wherever people read them - the change's
/// statusReason (the app's refusal) and decisions' reasons on the card and in lists, the audit entries and record history of
/// a person who is not an auditor, and the event stream.
/// </summary>
public class ReasonMaskingTests
{
    private const string Email = "laurence.lebihan@bon-app.example";

    private static WebShop Shop() => new(b =>
    {
        b.Configuration["Vetoable:Auditors"] = "alex";
        b.Services.AddScoped<ChargeService>();
        b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("orders.charge"), p => p.RequireRole("support")));
    }, v => v.AddActions<ChargeService>());

    private static async Task<Guid> Propose(WebShop shop)
    {
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Customer, Email)));
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("orders.charge", new { orderId = 1048 });
        return (await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human)).Id;
    }

    private static async Task<string> Everything(WebShop shop, Guid id, string who)
    {
        var http = shop.Http(shop.Token(who));
        var bodies = new List<string>();
        foreach (var url in new[] { $"/vetoable/changesets/{id}", "/vetoable/changesets?view=all", "/vetoable/records/Order/history?key=1048", $"/vetoable/audit?changeSet={id}" })
            bodies.Add((await http.Send(HttpMethod.Get, url)).Body.GetRawText());
        // The shared event stream (/vetoable/events) carries no reason at all: only the change's id, type and version (ADR 0017).
        return string.Join("\n", bodies);
    }

    [Fact]
    public async Task The_apps_refusal_reads_without_the_sensitive_value()
    {
        await using var shop = Shop();
        var id = await Propose(shop);
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Status, "Blocked")));
        var service = shop.Services.GetRequiredService<ChangeSetService>();
        await service.ApproveAsync(id, Principal.Human("priya"));
        var applied = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"/vetoable/changesets/{id}/apply")).Body.GetRawText();
        Assert.DoesNotContain(Email, applied); // the answer to apply, a problem or the change, in the app's words but masked
        var cs = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;
        Assert.Contains(Email, cs.StatusReason); // stored as the app wrote it

        var card = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"/vetoable/changesets/{id}")).Body;
        Assert.Equal("Customer *** has no credit", card.GetProperty("reason").GetString());
        Assert.DoesNotContain(Email, await Everything(shop, id, "priya"));
        Assert.DoesNotContain(Email, await Everything(shop, id, "jordan"));
    }

    [Fact]
    public async Task A_typed_reason_reads_without_the_sensitive_value()
    {
        await using var shop = Shop();
        var id = await Propose(shop);
        await shop.Services.GetRequiredService<ChangeSetService>().RejectAsync(id, Principal.Human("priya"), $"Customer {Email} has no credit");
        var card = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"/vetoable/changesets/{id}")).Body;
        Assert.Equal("Customer *** has no credit", card.GetProperty("decisions")[0].GetProperty("reason").GetString());
        var everything = await Everything(shop, id, "jordan");
        Assert.Contains("Customer *** has no credit", everything);
        Assert.DoesNotContain(Email, everything);
    }

    /// <summary>The hash a client computes from an entry as it got it.</summary>
    private static string Recomputed(System.Text.Json.JsonElement e) => AuditChain.Hash(e.GetProperty("prevHash").GetString()!, e.GetProperty("seq").GetInt64(),
        new AuditDraft(e.GetProperty("changeSetId").GetGuid(), e.GetProperty("event").GetString()!, e.GetProperty("actor").GetString()!,
            e.GetProperty("atUtc").GetDateTimeOffset(), e.GetProperty("payloadJson").GetString()!));

    [Fact]
    public async Task A_masked_entry_says_so_its_hash_is_not_recomputable_and_the_server_verifies_it()
    {
        await using var shop = Shop();
        var id = await Propose(shop);
        await shop.Services.GetRequiredService<ChangeSetService>().RejectAsync(id, Principal.Human("priya"), $"Customer {Email} has no credit");

        var person = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"/vetoable/audit?changeSet={id}")).Body.GetProperty("items").EnumerateArray().ToList();
        var rejected = person.Single(e => e.GetProperty("event").GetString() == "Rejected");
        Assert.True(rejected.GetProperty("masked").GetBoolean());
        Assert.NotEqual(rejected.GetProperty("hash").GetString(), Recomputed(rejected)); // why a client must not check it itself
        var proposed = person.Single(e => e.GetProperty("event").GetString() == "Proposed");
        Assert.False(proposed.GetProperty("masked").GetBoolean());
        Assert.Equal(proposed.GetProperty("hash").GetString(), Recomputed(proposed)); // nothing replaced: recomputable
        var history = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/records/Order/history?key=1048")).Body
            .GetProperty("items")[0].GetProperty("audit").EnumerateArray().Single(e => e.GetProperty("event").GetString() == "Rejected");
        Assert.True(history.GetProperty("masked").GetBoolean());
        Assert.True((await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, $"/vetoable/audit/verify?changeSet={id}")).Body.GetProperty("intact").GetBoolean());

        var auditor = (await shop.Http(shop.Token("alex")).Send(HttpMethod.Get, $"/vetoable/audit?changeSet={id}")).Body.GetProperty("items").EnumerateArray().ToList();
        Assert.All(auditor, e =>
        {
            Assert.False(e.GetProperty("masked").GetBoolean());
            Assert.Equal(e.GetProperty("hash").GetString(), Recomputed(e)); // the log as written
        });
        Assert.Contains(auditor, e => e.GetProperty("payloadJson").GetString()!.Contains(Email));
    }
}
