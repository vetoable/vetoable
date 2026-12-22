// The SQLite cases of tests/Vetoable.Matrix.Tests/CaptureOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>A SaveChanges interceptor the app has: stamps every new refund's reason.</summary>
public sealed class StampReasons : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> r, CancellationToken ct = default)
    {
        foreach (var x in e.Context!.ChangeTracker.Entries<Refund>().Where(x => x.State == EntityState.Added)) x.Entity.Reason += " [stamped]";
        return ValueTask.FromResult(r);
    }
}

/// <summary>ADR 0004 §1-§2 on every provider: capture point, before-image from the database, after-image check (A1b, A8, D5, D6).</summary>
[Collection("sqlite-db")]
public class CaptureOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private Shop Shop(Provider p, SaveChangesInterceptor? i = null) => new(useDatabase: dbs.Fresh(p), interceptor: i);
    private static Task<ChangeSet> Propose(Shop s, string action, object args) => s.Vetoable.ProposeAsync(s.Actions.Call(action, args), Jordan, InitiatorKind.Human);

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Single_row_single_command_is_captured_and_applied_A1b(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Propose(shop, "orders.hold", new { orderId = 1049, note = "n" });
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f is { Field: "Status", Before: "Delivered", After: "OnHold" });
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Interceptor_changes_are_shown_and_applied_A8(Provider p)
    {
        await using var shop = Shop(p, new StampReasons());
        var cs = await Propose(shop, "attachments.add", new { id = 9, base64 = "AQ==", tags = Array.Empty<string>() });
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var refund = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "late" }), Jordan, InitiatorKind.Human);
        Assert.Contains(refund.Diff.Changes.Single(c => c.Entity == "Refund").Fields, f => f is { Field: "Reason", After: "late [stamped]" });
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Detached_overwrite_shows_what_it_wipes_D6(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Propose(shop, "orders.overwrite", new { orderId = 1048, status = "Paid" });
        var fields = cs.Diff.Changes.Single().Fields;
        Assert.Contains(fields, f => f is { Field: "Customer", Before: "Sam", After: "" }); // the approver sees the wipe
        Assert.Contains(fields, f => f is { Field: "Paid", Before: "20", After: "0" });
        Assert.Contains(fields, f => f is { Field: "Status", Before: "Delivered", After: "Paid" });
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Deleting_a_stub_shows_the_real_row_D6(Provider p)
    {
        await using var shop = Shop(p);
        var cs = await Propose(shop, "orders.delete_stub", new { orderId = 1049 });
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f is { Field: "Customer", Before: "Bob", After: null });
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Value_the_column_cannot_keep_is_refused_D5(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Attachments.Add(new Attachment { Id = 3, Data = [1] }); return db.SaveChanges(); });
        var fits = await Propose(shop, "attachments.price", new { id = 3, price = 10.25m });
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(fits.Id, Priya)).Status);

        if (p == Provider.Sqlite) return; // SQLite keeps decimals exactly: nothing is lost, nothing to refuse
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, "attachments.price", new { id = 3, price = 10.005m }));
        Assert.Contains("does not fit", ex.Message);
    }
}
