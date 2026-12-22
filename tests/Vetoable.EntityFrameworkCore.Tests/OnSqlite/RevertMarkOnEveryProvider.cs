// The SQLite cases of tests/Vetoable.Matrix.Tests/RevertMarkOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>Review B-1: a revert is inserted and its original marked in one write, by CAS on the original, on every provider.</summary>
[Collection("sqlite-db")]
public class RevertMarkOnEveryProvider(Databases dbs)
{
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static ChangeSet Change(ChangeSetStatus status, Guid? revertOf = null) => new()
    {
        Id = Guid.NewGuid(), Version = 1, Status = status, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
        Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = new Diff([], [new PlannedEffect("email", "sent once")]), Fingerprint = "f",
        RequiredApprovals = 1, CreatedAtUtc = T, ExpiresAtUtc = T.AddDays(7), RevertOf = revertOf,
    };

    private static AuditDraft Audit(ChangeSet cs, string e) => new(cs.Id, e, "jordan", T, "{}");

    public static async Task Keeps_the_contract(IChangeSetStore store, Func<int>? effectRows = null)
    {
        var original = Change(ChangeSetStatus.Approved);
        await store.InsertAsync(original, Audit(original, "Proposed"), [], default);
        var applied = original with { Version = 2, Status = ChangeSetStatus.Applied };
        Assert.True(await store.TryUpdateAsync(applied, 1, Audit(original, "Applied"), [], default));
        var effects = effectRows?.Invoke();

        var lost = Change(ChangeSetStatus.Pending, original.Id);
        Assert.False(await store.TryInsertWithAsync(lost, Audit(lost, "Proposed"), [], applied with { Version = 2 }, 1, Audit(original, "RevertProposed"), [], default));
        Assert.Null(await store.GetAsync(lost.Id, default)); // the CAS lost: nothing of the revert either
        Assert.Equal(2, (await store.GetAsync(original.Id, default))!.Version);

        var revert = Change(ChangeSetStatus.Pending, original.Id);
        var marked = applied with { Version = 3 };
        var ev = ChangeSetEvent.For(marked, Audit(original, "RevertProposed"));
        Assert.True(await store.TryInsertWithAsync(revert, Audit(revert, "Proposed"), [], marked, 2, Audit(original, "RevertProposed"), [ev], default));
        Assert.Equal(revert.Id, (await store.GetAsync(revert.Id, default))!.Id);
        Assert.Equal((3L, ChangeSetStatus.Applied), ((await store.GetAsync(original.Id, default))!.Version, (await store.GetAsync(original.Id, default))!.Status));
        Assert.Equal(["Proposed", "Applied", "RevertProposed"], (await store.GetAuditAsync(default)).Where(e => e.ChangeSetId == original.Id).Select(e => e.Event));
        Assert.Equal("vetoable.changeset.revert_proposed", Assert.Single(await store.GetEventsAsync(original.Id, 2, default)).Type);
        Assert.Null(AuditChain.Verify(marked, await store.GetAuditAsync(default)));
        if (effects is { } before) Assert.Equal(before, effectRows!()); // the mark is not a second apply: no effect is sent again
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task One_write_for_the_revert_and_the_mark(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        int Effects() { using var scope = sp.CreateScope(); return scope.ServiceProvider.GetRequiredService<CleanDb>().Set<OutboxRow>().Count(o => o.Kind != OutboxRow.EventKind); }
        await Keeps_the_contract(sp.GetRequiredService<IChangeSetStore>(), Effects);
    }

    [Fact]
    public Task The_in_memory_store_does_the_same() => Keeps_the_contract(new InMemoryChangeSetStore());
}
