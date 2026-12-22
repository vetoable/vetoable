using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>An action that tells a customer, naming its data with outbox.Field (ADR 0016 §12).</summary>
public sealed class NoticeService(ShopDb db, IVetoableOutbox outbox)
{
    [AgentAction("notices.send", Description = "Tell the customer of an order")]
    public async Task Send(int orderId, string note, CancellationToken ct)
    {
        var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
        var rate = await db.TaxRates.SingleAsync(t => t.Id == 1, ct);
        order.Status = "Notified";
        var refund = new Refund { OrderId = orderId, Amount = 1m, Reason = "goodwill" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("notice",
            $"Tell {outbox.Field(order, o => o.Customer)}: {outbox.Field(order, o => o.Status)}, {outbox.Field(refund, r => r.Reason)}, {outbox.Field(rate, t => t.Region)}. {note}",
            JsonSerializer.Serialize(new { to = outbox.Field(order, o => o.Customer) }));
    }
}

/// <summary>Hides one row from everyone (a row scope), nothing else.</summary>
public sealed class HideRow(string entity, string key) : IRowScopeCheck
{
    public Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct) => Task.FromResult(record != new RecordRef(entity, key));
}

/// <summary>
/// ADR 0016 §12-13: a field an effect names reads as its value only for a person who may read that field (entity, row scope,
/// the sensitive right), *** for anyone else; people never get the payload; a reference the app did not make is refused.
/// </summary>
public class EffectFieldTests
{
    private const string Email = "nora.quinn@bon-app.example";

    private static async Task<(WebShop Shop, Guid Id)> Proposed(Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null, string note = "Thanks")
    {
        var shop = new WebShop(b =>
        {
            b.Services.AddScoped<NoticeService>();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("notices.send"), p => p.RequireRole("support")));
            configure?.Invoke(b);
        }, v => v.AddActions<NoticeService>());
        shop.Query(db => db.Orders.Where(o => o.Id == 1048).ExecuteUpdate(s => s.SetProperty(o => o.Customer, Email)));
        shop.Query(db => { db.TaxRates.Add(new TaxRate { Id = 1, Region = "ON", Rate = 0.13m }); return db.SaveChanges(); });
        var call = shop.Services.GetRequiredService<Vetoable.ActionRegistry>().Call("notices.send", new { orderId = 1048, note });
        var cs = await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human);
        return (shop, cs.Id);
    }

    private static async Task<JsonElement> Effect(WebShop shop, Guid id) =>
        (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"/vetoable/changesets/{id}")).Body.GetProperty("effects")[0];

    [Fact]
    public async Task The_effect_keeps_references_never_the_value()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var cs = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;
        var e = Assert.Single(cs.Diff.Effects);
        Assert.Equal("Tell {{field Order 1048 Customer}}: {{field Order 1048 Status}}, {{field Refund +1 Reason}}, {{field TaxRate 1 Region}}. Thanks", e.Description);
        Assert.DoesNotContain(Email, e.PayloadJson);
    }

    [Fact]
    public async Task A_person_without_the_sensitive_right_reads_stars_and_the_rest_as_it_will_be()
    {
        var (shop, id) = await Proposed();
        await using var _ = shop;
        var effect = await Effect(shop, id);
        Assert.Equal("Tell ***: Notified, goodwill, ON. Thanks", effect.GetProperty("text").GetString());
        Assert.Equal(["kind", "text"], effect.EnumerateObject().Select(p => p.Name).Order()); // never the payload (§13)
    }

    [Fact]
    public async Task A_sensitive_reader_on_the_list_reads_the_value()
    {
        var (shop, id) = await Proposed(b => b.Configuration["Vetoable:SensitiveReaders"] = "priya");
        await using var _ = shop;
        Assert.Equal($"Tell {Email}: Notified, goodwill, ON. Thanks", (await Effect(shop, id)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task The_hosts_policy_decides_per_field()
    {
        var (shop, id) = await Proposed(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Sensitive,
            p => p.RequireAssertion(c => c.Resource is "Order.Customer" && c.User.HasClaim("role", "manager")))));
        await using var _ = shop;
        Assert.Equal($"Tell {Email}: Notified, goodwill, ON. Thanks", (await Effect(shop, id)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_field_of_an_entity_the_person_may_not_read_is_stars()
    {
        var (shop, id) = await Proposed(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ReadEntity("TaxRate"), p => p.RequireRole("tax"))));
        await using var _ = shop;
        Assert.Equal("Tell ***: Notified, goodwill, ***. Thanks", (await Effect(shop, id)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_row_outside_the_persons_row_scope_is_stars()
    {
        var (shop, id) = await Proposed(b => b.Services.AddSingleton<IRowScopeCheck>(new HideRow("TaxRate", "1")));
        await using var _ = shop;
        Assert.Equal("Tell ***: Notified, goodwill, ***. Thanks", (await Effect(shop, id)).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_reference_the_app_did_not_make_is_refused()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Proposed(note: "{{field Order 1049 Customer}}"));
        Assert.Contains("IVetoableOutbox.Field", ex.Message);
    }

    [Fact]
    public void Without_a_reader_a_field_reads_stars()
    {
        Assert.Equal("Tell *** about the new refund", EffectText.ForPeople("Tell {{field Customer 2 Email}} about {{ref Refund +1}}"));
        Assert.Equal([new EffectField("Customer", "a b", "Email")], EffectText.Fields("{{field Customer a b Email}}")); // a key may hold spaces
    }
}
