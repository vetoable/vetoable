using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>An interceptor of the app that sends raw SQL of its own while Vetoable's store saves the suggestion at apply.</summary>
public sealed class RawWhileTheStoreSaves : SaveChangesInterceptor
{
    public bool Armed;
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> r, CancellationToken ct = default)
    {
        if (Armed && e.Context!.ChangeTracker.Entries<ChangeSetRow>().Any(x => x.State == EntityState.Modified))
        {
            Armed = false;
            await e.Context.Database.ExecuteSqlRawAsync("UPDATE \"Orders\" SET \"Status\" = 'Hijacked'", ct);
        }
        return await base.SavingChangesAsync(e, r, ct);
    }
}

/// <summary>Fails the insert of an audit row: what a crash between a chain's head and its entry would be.</summary>
public sealed class FailAuditInsert : DbCommandInterceptor
{
    public bool On, Hit;
    private void Check(DbCommand c)
    {
        if (On && c.CommandText.Contains("INSERT INTO \"Audit\" (", StringComparison.Ordinal)) // the entry itself, not the head's count that reads the same table
        {
            Hit = true;
            throw new InvalidOperationException("crash between the head and the entry");
        }
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Check(c); return base.ReaderExecutingAsync(c, e, r, ct); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Check(c); return base.NonQueryExecutingAsync(c, e, r, ct); }
}

/// <summary>Counts the reads of the audit table.</summary>
public sealed class AuditReads : DbCommandInterceptor
{
    public int Count;
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    {
        if (c.CommandText.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) && c.CommandText.Contains("\"Audit\"", StringComparison.Ordinal)) Count++;
        return base.ReaderExecutingAsync(c, e, r, ct);
    }
}

/// <summary>
/// ADR 0029 §9, the review of the follow-up: only the store's own head statement is let through a run's guard, by the text it
/// announces; an append with no transaction of the caller's gets one; the sweeper does not verify a newer version's suggestion again.
/// </summary>
public class StoreCommandTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");

    [Fact]
    public void Only_the_statement_the_store_announced_is_its_own()
    {
        Assert.False(VetoableRun.IsStoreCommand("UPDATE x"));
        using (VetoableRun.AnnounceStoreCommand("UPDATE heads SET n = n + 1"))
        {
            Assert.True(VetoableRun.IsStoreCommand("UPDATE heads SET n = n + 1"));
            Assert.False(VetoableRun.IsStoreCommand("UPDATE heads SET n = n + 1; DELETE FROM orders")); // not a prefix, not a look-alike
            Assert.False(VetoableRun.IsStoreCommand("UPDATE \"Orders\" SET \"Status\" = 'Hijacked'"));
        }
        Assert.False(VetoableRun.IsStoreCommand("UPDATE heads SET n = n + 1")); // and only while it is being sent
    }

    [Fact]
    public async Task Raw_sql_of_the_apps_interceptor_while_the_store_saves_at_apply_is_still_refused()
    {
        var raw = new RawWhileTheStoreSaves();
        await using var shop = new Shop(autoApply: false, interceptor: raw);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "n" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        raw.Armed = true;
        var result = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.False(raw.Armed); // it did try, in the store phase of the run
        Assert.Equal(ChangeSetStatus.Failed, result.Status); // before: every raw statement was let through there, and the orders were rewritten
        Assert.Contains("raw SQL", result.StatusReason);
        Assert.DoesNotContain("Hijacked", shop.Query(db => db.Orders.Select(o => o.Status).ToList()));
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status)); // and the apply itself rolled back
    }

    [Fact]
    public async Task An_append_with_no_transaction_of_the_callers_writes_the_entry_and_its_head_together_or_neither()
    {
        var fail = new FailAuditInsert();
        await using var shop = new Shop(interceptor: fail, extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        await store.ListAsync([ChangeSetStatus.Pending], 1, default);
        var log = shop.Services.GetRequiredService<IVetoableAuditLog>();
        var subject = Guid.NewGuid();
        async Task Append()
        {
            using var scope = shop.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
            Assert.Null(db.Database.CurrentTransaction); // the caller opened none
            await log.AppendAsync(db, new PackageAuditDraft(subject, "fake.Noted", "priya", "{}"));
            Assert.Null(db.Database.CurrentTransaction); // and none is left open
        }

        await Append();
        var entry = Assert.Single(await store.GetAuditAsync(subject, default));
        Assert.Equal(new AuditChainHead(subject, 1, entry.Seq), await ((IAuditChainHeads)store).GetChainHeadAsync(subject, default));

        fail.On = true; // the entry cannot be written: the head, counted first, must not stay counted
        await Assert.ThrowsAnyAsync<Exception>(Append);
        Assert.True(fail.Hit); // it was the entry's insert that failed, after the head was counted
        fail.On = false;
        Assert.Equal(new AuditChainHead(subject, 1, entry.Seq), await ((IAuditChainHeads)store).GetChainHeadAsync(subject, default)); // before: 2 entries counted, 1 written
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact); // no false alarm
    }

    [Fact]
    public async Task The_sweeper_leaves_a_newer_versions_suggestion_alone_and_does_not_verify_it_again_every_round()
    {
        var reads = new AuditReads();
        await using var shop = new Shop(autoApply: false, interceptor: reads, extra: s => s.AddVetoableBackground<ShopDb>(o => o.Batch = 10));
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "n" }), Jordan, InitiatorKind.Human);
        cs = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var later = cs with { Version = cs.Version + 1, ApplyRequested = true }; // as a later version left it: an event this build does not know, and an apply asked for
        Assert.True(await store.TryUpdateAsync(later, cs.Version, new AuditDraft(cs.Id, "ApprovalNoted", "priya", DateTimeOffset.UtcNow, "{}"), [], default));
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();

        reads.Count = 0;
        Assert.Equal(0, await sweeper.SweepOnceAsync(default));
        Assert.True(reads.Count > 0); // the first round reads its chain and finds the entry
        reads.Count = 0;
        for (var i = 0; i < 5; i++) Assert.Equal(0, await sweeper.SweepOnceAsync(default));
        Assert.Equal(0, reads.Count); // later rounds do not read or verify it again
        var stored = (await store.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Approved, later.Version, 0), (stored.Status, stored.Version, stored.Attempts)); // untouched
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }
}
