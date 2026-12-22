// The SQLite cases of tests/Vetoable.Matrix.Tests/RowScopeOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0006 on every provider: Jordan sees region ON, Priya sees QC, everyone else sees all (E12, A27, F11, E11).</summary>
[Collection("sqlite-db")]
public class RowScopeOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal JordanViaAgent = Jordan.Via(Principal.Agent("agent:refunds"));
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");
    private static readonly Principal Petro = Principal.Human("petro");

    private Shop Shop(Provider p, bool autoApply = true, Action<VetoableBuilder>? more = null) => new(autoApply, useDatabase: dbs.Fresh(p), configureVetoable: v =>
    {
        v.AddRowScope<Order>(who => who.Id switch
        {
            "jordan" => o => o.Region == "ON",
            "priya" => o => o.Region == "QC",
            _ => o => true,
        });
        v.AddRowScope<Refund, Order>(r => r.Order);
        more?.Invoke(v);
    });

    private static Task<ChangeSet> Propose(Shop s, string action, object args, Principal? who = null) =>
        s.Vetoable.ProposeAsync(s.Actions.Call(action, args), who ?? Jordan, InitiatorKind.Human);

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Agent_reads_only_rows_its_user_may_see_and_hidden_looks_missing_E12_F11(Provider p)
    {
        await using var shop = Shop(p);
        var q = shop.Services.GetRequiredService<IVetoableQuery>();
        var rows = await q.QueryAsync(new QueryRequest("Order", []), JordanViaAgent, default);
        Assert.Equal([1048], rows.Select(r => (int)r["Id"]!));
        Assert.Null(await q.GetAsync("Order", "1049", JordanViaAgent, default));
        Assert.Null(await q.GetAsync("Order", "424242", JordanViaAgent, default)); // same answer as outside the scope
        Assert.NotNull(await q.GetAsync("Order", "1048", JordanViaAgent, default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Child_rows_inherit_the_parents_scope(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Amount = 1m, Reason = "a" }); db.Refunds.Add(new Refund { OrderId = 1049, Amount = 1m, Reason = "b" }); return db.SaveChanges(); });
        var rows = await shop.Services.GetRequiredService<IVetoableQuery>().QueryAsync(new QueryRequest("Refund", []), JordanViaAgent, default);
        Assert.Equal(["a"], rows.Select(r => (string)r["Reason"]!));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Changing_a_row_outside_the_scope_is_refused_as_not_found(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, "refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }));
        Assert.Equal("Order 1049 was not found.", ex.Message);
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Moving_a_row_out_of_the_scope_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        var call = shop.Actions.Call(BuiltInActionNames.UpdateFields, new { entity = "Order", key = "1048", fields = new Dictionary<string, object> { ["Region"] = "QC" } });
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(call, Jordan, InitiatorKind.Human));
        Assert.Contains("outside what the author may see", ex.Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Referenced_rows_are_checked_before_the_action_reads_them_A27(Provider p)
    {
        await using var shop = Shop(p);
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, "orders.copy_customer", new { orderId = 1049, fileId = 5 }));
        Assert.Equal("Order 1049 was not found.", ex.Message);
        Assert.Equal(ChangeSetStatus.Pending, (await Propose(shop, "orders.copy_customer", new { orderId = 1048, fileId = 5 })).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Approval_counts_only_from_someone_who_sees_every_changed_row_E11(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Propose(shop, "refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, Priya)); // Priya sees QC only
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Petro)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Required_row_scope_stops_startup_when_an_entity_has_none(Provider p)
    {
        await using var shop = Shop(p, more: v => v.RequireRowScope());
        var ex = Assert.ThrowsAny<Exception>(() => shop.Services.GetRequiredService<SemanticModel>());
        Assert.Contains("Row scope is required", ex.ToString());
    }

    /// <summary>F6: the same answer whether the row is outside the scope (with any value) or missing.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Update_fields_gives_one_answer_for_rows_outside_the_scope_and_missing_rows_F6(Provider p)
    {
        await using var shop = Shop(p);
        async Task<string> Try(string key, string status)
        {
            var call = shop.Actions.Call(BuiltInActionNames.UpdateFields, new { entity = "Order", key, fields = new Dictionary<string, object> { ["Status"] = status } });
            try { await shop.Vetoable.ProposeAsync(call, Jordan.Via(Principal.Agent("agent:mcp")), InitiatorKind.Agent); return "proposed"; }
            catch (Exception ex) { return AgentView.SafeError(ex).Replace(key, "#"); }
        }
        var same = await Try("1049", "Delivered"); // 1049 is QC: outside Jordan's scope, and the guess is right
        var other = await Try("1049", "Lost");
        var missing = await Try("424242", "Lost");
        Assert.Equal(same, other);
        Assert.Equal(other, missing);
        Assert.Equal("Order # was not found.", missing);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_many_to_many_join_row_is_seen_only_by_who_sees_both_of_its_ends(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<LabelActions>(), configureVetoable: v =>
            v.AddActions<LabelActions>().AddRowScope<Order>(who => who.Id switch { "jordan" => o => o.Region == "ON", "priya" => o => o.Region == "QC", _ => o => true }));
        shop.Query(db => { db.Labels.Add(new Label { Id = 7, Name = "fragile" }); return db.SaveChanges(); });
        var cs = await Propose(shop, "orders.label", new { orderId = 1049, labelId = 7 }, Marcus); // 1049 is QC's
        Assert.Equal(("LabelOrder", "7,1049"), (cs.Diff.Changes.Single().Entity, cs.Diff.Changes.Single().Key)); // the join row alone

        Assert.Equal(cs.Diff.Changes, await shop.Vetoable.HiddenRowsAsync(Jordan, cs)); // before: no scope on a join table meant "every row allowed"
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(cs.Id, Jordan));
        Assert.Empty(await shop.Vetoable.HiddenRowsAsync(Priya, cs));
        Assert.Equal(ChangeSetStatus.Approved, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(cs.Id, Priya)).Status);
        Assert.Equal([7], shop.Query(db => db.Orders.Where(o => o.Id == 1049).SelectMany(o => o.Labels).Select(l => l.Id).ToList()));

        var off = await Propose(shop, "orders.unlabel", new { orderId = 1049, labelId = 7 }, Marcus); // taking it off is the same row, deleted
        Assert.Equal(ChangeKind.Deleted, off.Diff.Changes.Single().Kind);
        Assert.False(await shop.Vetoable.SeesEveryRowAsync(Jordan, off));
        Assert.True(await shop.Vetoable.SeesEveryRowAsync(Priya, off));
    }
}
