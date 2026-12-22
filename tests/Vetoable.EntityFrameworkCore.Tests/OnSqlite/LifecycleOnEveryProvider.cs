// The SQLite cases of tests/Vetoable.Matrix.Tests/LifecycleOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0005 on every provider: events are written with the ChangeSet's write; the outbox works outside Vetoable (B21).</summary>
[Collection("sqlite-db")]
public class LifecycleOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Events_are_written_in_the_same_write_as_the_changeset(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Query(db => { db.Orders.Single(o => o.Id == 1049).Status = "Changed"; return db.SaveChanges(); });
        await shop.Vetoable.ApplyAsync(cs.Id); // Stale: the apply rolled back, the Stale transition is its own write

        var events = shop.Query(db => db.Set<OutboxRow>().Where(o => o.Kind == OutboxRow.EventKind).OrderBy(o => o.Version).ToList());
        Assert.Equal([$"{cs.Id}:1", $"{cs.Id}:2", $"{cs.Id}:3"], events.Select(e => e.Id));
        Assert.Equal(["vetoable.changeset.proposed", "vetoable.changeset.approved", "vetoable.changeset.stale"], events.Select(e => e.Description));
        Assert.All(events, e => Assert.Contains("\"specversion\":\"1.0\"", e.PayloadJson));
        Assert.All(events, e => Assert.DoesNotContain("OnHold", e.PayloadJson));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_outbox_works_in_the_apps_own_code_path_B21(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        using (var scope = shop.Services.CreateScope())
        {
            var outbox = scope.ServiceProvider.GetRequiredService<IVetoableOutbox>();
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            db.Orders.Single(o => o.Id == 1048).Status = "Shipped";
            outbox.Enqueue("email", "Shipped order 1048", """{"to":"sam@example.test"}""");
            await db.SaveChangesAsync(); // the app's own save: the row and the effect commit together
        }
        var row = shop.Query(db => db.Set<OutboxRow>().Single(o => o.Kind == "email"));
        Assert.Equal(Guid.Empty, row.ChangeSetId);
        Assert.Contains("sam@example.test", row.PayloadJson);
    }
}
