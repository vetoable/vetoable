// The SQLite cases of tests/Vetoable.Matrix.Tests/S2TailsTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

public sealed class TailActions(ShopDb db, IVetoableOutbox outbox)
{
    [AgentAction("s2.many_effects")]
    public async Task ManyEffects(int count, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Notified";
        await db.SaveChangesAsync(ct);
        for (var i = 0; i < count; i++) outbox.Enqueue("email", $"mail {i}");
    }

    /// <summary>Writes a row the agent never named and that does not exist (a stub of a missing order).</summary>
    [AgentAction("s2.touch_missing")]
    public async Task TouchMissing(CancellationToken ct)
    {
        var stub = new Order { Id = 999_999 };
        db.Attach(stub);
        stub.Status = "x";
        db.Entry(stub).Property(x => x.Status).IsModified = true;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>T4b.3: outbox positions past 999 effects; "was not found" for rows the action chose is for people only.</summary>
[Collection("sqlite-db")]
public class S2TailsTests(Databases dbs)
{
    private Shop Shop(Provider p) =>
        new(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<TailActions>(), configureVetoable: v => v.AddActions<TailActions>());

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Effects_past_999_stay_inside_their_version_in_order(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("s2.many_effects", new { count = 1500 }), Principal.Human("priya"), InitiatorKind.Human);
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        var rows = shop.Query(db => db.Set<OutboxRow>().Where(o => o.ChangeSetId == cs.Id).OrderBy(o => o.Position).ToList());
        var effects = rows.Where(r => r.Kind != OutboxRow.EventKind).ToList();
        Assert.Equal(1500, effects.Count);
        Assert.Equal(Enumerable.Range(0, 1500).Select(i => $"mail {i}"), effects.Select(e => e.Description)); // delivery order = planned order
        var applied = rows.Single(r => r.Kind == OutboxRow.EventKind && r.Version == done.Version);
        Assert.All(effects, e => Assert.InRange(e.Position, applied.Position + 1, (done.Version + 1) * OutboxRow.PositionsPerVersion - 1));
    }

    [Fact]
    public async Task More_effects_than_a_version_can_hold_are_refused()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<TailActions>(), configureVetoable: v => v.AddActions<TailActions>());
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("s2.many_effects", new { count = OutboxRow.MaxEffects + 1 }), Principal.Human("priya"), InitiatorKind.Human));
        Assert.Contains("at most", ex.Message);
    }

    [Fact]
    public async Task A_missing_row_the_action_chose_is_named_for_people_only()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<TailActions>(), configureVetoable: v => v.AddActions<TailActions>());
        var ex = await Assert.ThrowsAsync<VetoablePeopleOnlyException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("s2.touch_missing", new { }), Principal.Human("priya"), InitiatorKind.Human));
        Assert.Equal("Order 999999 was not found.", ex.Message); // people and the audit
        Assert.DoesNotContain("Order", AgentView.SafeError(ex)); // an agent
    }
}
