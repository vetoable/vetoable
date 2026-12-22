// The SQLite cases of tests/Vetoable.Matrix.Tests/ApplyClaimsContractTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0032 §6: one contract for the stores that let one runner at a time apply a suggestion (<see cref="IApplyClaims"/>) - the
/// memory store and EF on three providers. A store of your own, or one that wraps these, keeps the promise when it passes this.
/// </summary>
[Collection("sqlite-db")]
public class ApplyClaimsContractTests(Databases dbs)
{
    public static IEnumerable<object[]> Stores() => [["memory"], .. Databases.Providers.Select(p => new object[] { p.ToString() })];

    private (IChangeSetStore Store, IAsyncDisposable Life) Make(string kind)
    {
        if (kind == "memory") return (new InMemoryChangeSetStore(), new ServiceCollection().BuildServiceProvider());
        var use = dbs.Fresh(Enum.Parse<Provider>(kind));
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddLogging();
        s.AddDbContext<CleanDb>(o => use(o));
        s.AddVetoable<CleanDb>();
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        return (sp.GetRequiredService<IChangeSetStore>(), sp);
    }

    private static readonly DateTimeOffset T = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>A stored suggestion, then Approved by one person: applied on its own (the sweeper's kind) or waiting for a press.</summary>
    private static async Task<ChangeSet> Approved(IChangeSetStore store, bool applyRequested, bool claimWithTheApproval = false)
    {
        var cs = Coherent.Change(new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("x", "s", "{}"), Diff = Diff.Empty, Fingerprint = "", RequiredApprovals = 1, CreatedAtUtc = T, ExpiresAtUtc = T.AddDays(7),
        });
        await store.InsertAsync(cs, Coherent.Proposed(cs), [], default);
        var (next, audit) = Coherent.Decided(cs, "priya", Decision.Approve, T);
        next = next with { ApplyRequested = applyRequested };
        Assert.True(claimWithTheApproval
            ? await ((IApplyClaims)store).TryUpdateAndClaimApplyAsync(next, cs.Version, audit, [], T + Lease, default)
            : await store.TryUpdateAsync(next, cs.Version, audit, [], default));
        return next;
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task One_runner_gets_the_claim_and_it_holds_until_its_time(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var claims = Assert.IsAssignableFrom<IApplyClaims>(store);
        var cs = await Approved(store, applyRequested: true);
        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T, default));

        Assert.False(await claims.TryClaimApplyAsync(cs.Id, cs.Version - 1, T, T + Lease, default)); // not the version the runner read
        Assert.False(await claims.TryClaimApplyAsync(Guid.NewGuid(), 1, T, T + Lease, default)); // no such suggestion
        var taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + Lease, default))));
        Assert.Single(taken, t => t); // eight runners at once, one claim

        Assert.Equal(T + Lease, await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        Assert.Equal(cs.Version, (await store.GetAsync(cs.Id, default))!.Version); // a claim moves no version
        Assert.Equal(2, (await store.GetAuditAsync(cs.Id, default)).Count); // and writes no entry
        Assert.False(await claims.TryClaimApplyAsync(cs.Id, cs.Version, (T + Lease).AddTicks(-1), T + Lease + Lease, default)); // a tick left: held
        Assert.Empty(await store.ListDueAsync(T.AddSeconds(1), 10, default)); // held: the sweeper is not shown it

        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T + Lease, default)); // at its time it no longer holds
        Assert.Single(await store.ListDueAsync(T + Lease, 10, default)); // due again
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T + Lease, T + Lease + Lease, default)); // free for the next runner
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task A_release_gives_back_only_ones_own_claim(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var claims = (IApplyClaims)store;
        var cs = await Approved(store, applyRequested: true);
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + Lease, default));

        await claims.ReleaseApplyAsync(cs, (T + Lease).AddTicks(1), default); // somebody else's claim: left alone
        Assert.NotNull(await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        await claims.ReleaseApplyAsync(cs, T + Lease, default);
        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        Assert.Single(await store.ListDueAsync(T, 10, default)); // back on its schedule: due now
        await claims.ReleaseApplyAsync(cs, T + Lease, default); // twice is harmless
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + Lease, default));
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task Every_write_of_a_new_version_ends_the_claim_and_only_an_approved_suggestion_can_be_claimed(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var claims = (IApplyClaims)store;

        // The approval's own write can carry the claim: there is no moment of "Approved" without it.
        var cs = await Approved(store, applyRequested: true, claimWithTheApproval: true);
        Assert.Equal(T + Lease, await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        Assert.Empty(await store.ListDueAsync(T, 10, default));
        Assert.False(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + Lease, default));

        // A scheduled retry (still Approved, a new version) ends it: due when the retry says, not when the claim would have ended.
        var retry = cs with { Version = cs.Version + 1, Attempts = 1, NextAttemptAtUtc = T.AddSeconds(2) };
        Assert.True(await store.TryUpdateAsync(retry, cs.Version, new AuditDraft(cs.Id, "ApplyRetryScheduled", "vetoable:system", T, AuditPayload.Retry(1, "busy")), [], default));
        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        Assert.Empty(await store.ListDueAsync(T.AddSeconds(1), 10, default));
        Assert.Single(await store.ListDueAsync(T.AddSeconds(2), 10, default));

        // A terminal write ends it too, and what is no longer Approved cannot be claimed.
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, retry.Version, T, T + Lease, default));
        var failed = retry with { Version = retry.Version + 1, Status = ChangeSetStatus.Failed, StatusReason = "no" };
        Assert.True(await store.TryUpdateAsync(failed, retry.Version, new AuditDraft(cs.Id, "Failed", "vetoable:system", T, AuditPayload.Reason("no")), [], default));
        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T, default));
        Assert.False(await claims.TryClaimApplyAsync(cs.Id, failed.Version, T, T + Lease, default));
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task A_claim_left_on_a_suggestion_that_waits_for_a_person_is_not_the_sweepers(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var claims = (IApplyClaims)store;
        var cs = await Approved(store, applyRequested: false); // a person presses Apply; the runner dies
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + Lease, default));

        Assert.Empty(await store.ListDueAsync(T, 10, default));
        Assert.Empty(await store.ListDueAsync(T + Lease + Lease, 10, default)); // run out: still nothing for the sweeper, on every store
        Assert.Empty(await store.ListDueAsync(T + Lease + Lease, 10, default));
        Assert.Single(await store.ListDueAsync(cs.ExpiresAtUtc, 10, default)); // only its time to live brings it up
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T + Lease + Lease, T + Lease + Lease + Lease, default)); // a person presses again
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task A_claim_is_believed_for_an_hour_at_most(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var claims = (IApplyClaims)store;
        var cs = await Approved(store, applyRequested: true);

        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T.AddDays(3650), default)); // a clock that jumped, a row edited by hand
        Assert.Null(await claims.GetApplyHeldUntilAsync(cs.Id, T, default)); // not believed
        Assert.Single(await store.ListDueAsync(T, 10, default)); // so the sweeper still finds it
        Assert.True(await claims.TryClaimApplyAsync(cs.Id, cs.Version, T, T + IApplyClaims.LongestHeld, default)); // and a runner still gets it
        Assert.Equal(T + IApplyClaims.LongestHeld, await claims.GetApplyHeldUntilAsync(cs.Id, T, default)); // exactly an hour is believed
    }
}
