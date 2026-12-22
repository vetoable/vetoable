using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0006, the review of the evidence follow-up: a row of a many-to-many join table is seen exactly when the rows at both of its
/// ends are. No scope can be declared on a join table, so "every row allowed" there showed tenant B's suggestion to tenant A's
/// staff and let them approve it. Order 2000 is tenant QC's; Priya's scope is ON.
/// </summary>
public class JoinRowScopeTests
{
    private const string P = "/vetoable/changesets";

    private static WebShop Shop()
    {
        var shop = new WebShop(b =>
        {
            b.Services.AddScoped<LabelActions>();
            b.Services.AddAuthorization(o =>
            {
                o.AddPolicy(VetoablePolicies.ProposeAction("orders.label"), p => p.RequireRole("support"));
                o.AddPolicy(VetoablePolicies.ProposeAction("orders.unlabel"), p => p.RequireRole("support"));
            });
        }, v => v.AddActions<LabelActions>().AddRowScope<Order>(p => p.Id switch { "priya" => o => o.Region == "ON", _ => o => true }));
        shop.Users.Roles["sam"] = ["support"];
        shop.Query(db =>
        {
            db.Labels.Add(new Label { Id = 7, Name = "fragile" });
            db.Orders.Add(new Order { Id = 2000, Customer = "Zed Zebra", Region = "QC", Paid = 100m, Labels = [new Label { Id = 8, Name = "gift" }] });
            return db.SaveChanges();
        });
        return shop;
    }

    private static async Task<Guid> Propose(WebShop shop, string action, int order, int label)
    {
        var (status, body, _) = await shop.Http(shop.Token("sam")).Send(HttpMethod.Post, P, new { action, arguments = new { orderId = order, labelId = label } });
        Assert.True(status == 201, body.GetRawText());
        return body.GetProperty("id").GetGuid();
    }

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string who, string path) => shop.Http(shop.Token(who)).Send(HttpMethod.Get, path);
    private static IEnumerable<Guid> Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());

    [Fact]
    public async Task An_end_that_only_looks_new_because_its_key_starts_with_a_plus_is_judged_like_any_row_and_only_a_marked_reference_is_skipped()
    {
        await using var shop = Shop();
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var priya = Principal.Human("priya");
        // The record path never skips an end: a key "+2000" names a row that is not in her scope (here, not there at all).
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("LabelOrder", "8,+2000"), default)); // before: seen, the order end was skipped
        // The diff path skips an end only when the field says it is a reference to a row the same change creates.
        FieldChange Label() => new("LabelsId", null, "8");
        var viaRef = new EntityChange("LabelOrder", "8,+1", ChangeKind.Added, [Label(), new FieldChange("OrdersId", null, "+1") { Ref = "Order" }]);
        var lookalike = new EntityChange("LabelOrder", "8,+1", ChangeKind.Added, [Label(), new FieldChange("OrdersId", null, "+1")]);
        Assert.True(await rows.CanSeeChangeAsync(priya, viaRef, default));
        Assert.False(await rows.CanSeeChangeAsync(priya, lookalike, default)); // before: seen
    }

    [Theory, InlineData("orders.label", 7), InlineData("orders.unlabel", 8)]
    public async Task A_label_put_on_or_taken_off_another_tenants_order_is_not_listed_not_read_and_not_approved(string action, int label)
    {
        await using var shop = Shop();
        var service = shop.Services.GetRequiredService<ChangeSetService>();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var (priya, marcus) = (Principal.Human("priya"), Principal.Human("marcus"));
        var hidden = await Propose(shop, action, 2000, label);
        var cs = (await store.GetAsync(hidden, default))!;
        var row = Assert.Single(cs.Diff.Changes); // the diff holds the join row and nothing else: no Order row to judge it by
        Assert.Equal(("LabelOrder", $"{label},2000"), (row.Entity, row.Key));

        // List: not in any view of hers; there for someone who sees the order.
        foreach (var view in new[] { "all", "waiting-for-me", "mine" })
        {
            var page = (await Get(shop, "priya", $"{P}?view={view}")).Body;
            Assert.DoesNotContain(hidden, Ids(page)); // before: listed
            Assert.DoesNotContain("2000", page.GetRawText());
        }
        Assert.Contains(hidden, Ids((await Get(shop, "marcus", $"{P}?view=waiting-for-me")).Body));

        // Get: a missing one for her.
        Assert.Equal(404, (await Get(shop, "priya", $"{P}/{hidden}")).Status); // before: 200, with the diff
        Assert.Equal(200, (await Get(shop, "marcus", $"{P}/{hidden}")).Status);
        Assert.Equal(404, (await Get(shop, "priya", $"/vetoable/audit?changeSet={hidden}")).Status);

        // Approve: over HTTP and through the service itself.
        Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{hidden}/approve", new { })).Status);
        Assert.False(await service.SeesEveryRowAsync(priya, cs));
        var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(hidden, priya)); // before: accepted
        Assert.Contains("cannot see every row", refused.Message);
        Assert.Empty((await store.GetAsync(hidden, default))!.Approvals);
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApproveAsync(hidden, marcus)).Status); // someone who sees the order may
    }

    [Fact]
    public async Task A_label_on_an_order_of_her_own_tenant_is_hers_to_read_and_approve()
    {
        await using var shop = Shop();
        var service = shop.Services.GetRequiredService<ChangeSetService>();
        var visible = await Propose(shop, "orders.label", 1048, 7);
        Assert.Equal([visible], Ids((await Get(shop, "priya", $"{P}?view=waiting-for-me")).Body));
        Assert.Equal(200, (await Get(shop, "priya", $"{P}/{visible}")).Status);
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApproveAsync(visible, Principal.Human("priya"))).Status);
    }

    [Theory, InlineData("7"), InlineData("7,"), InlineData("7,x"), InlineData("7,2000,1"), InlineData(",1048"), InlineData("7,424242")]
    public async Task A_join_row_whose_key_cannot_be_read_or_leads_nowhere_stays_hidden(string key)
    {
        await using var shop = Shop();
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var priya = Principal.Human("priya");
        Assert.False(await rows.CanSeeRowAsync(priya, new RecordRef("LabelOrder", key), default));
        Assert.False(await rows.CanSeeChangeAsync(priya, new EntityChange("LabelOrder", key, ChangeKind.Added, []), default));
        Assert.True(await rows.CanSeeRowAsync(priya, new RecordRef("LabelOrder", "7,1048"), default)); // the control: both ends read and seen
    }
}
