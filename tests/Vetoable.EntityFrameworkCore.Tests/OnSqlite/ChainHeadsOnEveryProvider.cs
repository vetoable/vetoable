// The SQLite cases of tests/Vetoable.Matrix.Tests/ChainHeadsOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>An action of a package that writes its own row and, in the same run, its own audit entry about it.</summary>
public sealed class NotedActions(ShopDb db, IVetoableAuditLog log)
{
    public static Guid SubjectOf(int id) => new($"00000000-0000-0000-0000-{id:D12}");

    [AgentAction("fake.notes.add_noted", Description = "Add a note and say so in the log", Label = "Add a noted note")]
    [ActionRight("lessons.manage")]
    public async Task AddNoted(int id, string text, CancellationToken ct)
    {
        db.Set<FakeNote>().Add(new FakeNote { Id = id, Text = text });
        await db.SaveChangesAsync(ct);
        await log.AppendAsync(db, new PackageAuditDraft(SubjectOf(id), "fake.NoteAdded", "priya", $"{{\"id\":{id}}}"), ct); // inside the run: its transaction, its context
    }
}

/// <summary>
/// ADR 0029 §9: a chain's head is counted by the database, under the head's own row lock. Appends that really overlap, to a
/// chain whose writers locked nothing first (a package's own subject), leave the right count and one unforked chain.
/// </summary>
[Collection("sqlite-db")]
public class ChainHeadsOnEveryProvider(Databases dbs)
{
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Overlapping_appends_to_a_chain_nobody_locked_keep_the_count_right_and_the_chain_whole(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        await store.ListAsync([ChangeSetStatus.Pending], 1, default); // the tables are there before the writers start
        var log = shop.Services.GetRequiredService<IVetoableAuditLog>();
        var subject = Guid.NewGuid(); // no change set, no row of the package's: nothing for a writer to lock but the head
        const int writers = 12;
        var inside = 0;
        var together = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<bool> Append(int i)
        {
            using var scope = shop.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                if (Interlocked.Increment(ref inside) >= (p == Provider.Sqlite ? 1 : writers)) together.TrySetResult(); // SQLite lets one writer begin at a time
                await Task.WhenAny(together.Task, Task.Delay(TimeSpan.FromSeconds(10)));
                await log.AppendAsync(db, new PackageAuditDraft(subject, "fake.Noted", $"writer{i}", $"{{\"n\":{i}}}"));
                await tx.CommitAsync();
                return true;
            }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException) { return false; } // a provider may refuse a writer under contention: never a wrong count
        }

        var written = (await Task.WhenAll(Enumerable.Range(0, writers).Select(i => Task.Run(() => Append(i))))).Count(ok => ok);
        Assert.True(written >= 2, $"only {written} of {writers} appends went through: nothing overlapped");
        var chain = await store.GetAuditAsync(subject, default);
        Assert.Equal(written, chain.Count);
        Assert.Null(AuditChain.FindBreak(chain)); // one chain: each entry links to the one before it
        Assert.Equal(chain.Count, chain.Select(e => e.PrevHash).Distinct().Count()); // no two entries after one
        Assert.Equal(new AuditChainHead(subject, written, chain[^1].Seq), await ((IAuditChainHeads)store).GetChainHeadAsync(subject, default)); // counted by the database, not read and written back
        var verify = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.True(verify.Intact, string.Join("; ", verify.Problems.Select(x => x.Text))); // no false alarm
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_package_action_appends_its_own_entry_from_inside_its_run_in_the_dry_run_and_at_apply(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), extra: s => { s.AddVetoablePackage(new FakePackage(1)); s.AddScoped<NotedActions>(); },
            configureVetoable: v => { v.AddPackageActions<FakeActions>("fake"); v.AddPackageActions<NotedActions>("fake"); });
        shop.Auth.Rights.Add("lessons.manage");
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var subject = NotedActions.SubjectOf(7);

        // The dry run runs the action, entry and head included, and rolls all of it back.
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add_noted", new { id = 7, text = "n" }), Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Empty(await store.GetAuditAsync(subject, default));
        Assert.Null(await ((IAuditChainHeads)store).GetChainHeadAsync(subject, default));

        // The apply runs it again inside its transaction: the row, the entry and the head are one write.
        var applied = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.True(applied.Status == ChangeSetStatus.Applied, applied.StatusReason);
        var entry = Assert.Single(await store.GetAuditAsync(subject, default));
        Assert.Equal("fake.NoteAdded", entry.Event);
        Assert.Equal(new AuditChainHead(subject, 1, entry.Seq), await ((IAuditChainHeads)store).GetChainHeadAsync(subject, default));
        Assert.Equal(7, shop.Query(db => db.Set<FakeNote>().Single().Id));
        var verify = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.True(verify.Intact, string.Join("; ", verify.Problems.Select(x => x.Text)));
    }
}
