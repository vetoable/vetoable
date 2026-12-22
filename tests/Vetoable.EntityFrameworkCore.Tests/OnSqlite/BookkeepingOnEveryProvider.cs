// The SQLite cases of tests/Vetoable.Matrix.Tests/BookkeepingOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>The app's own store, whose write of one kind of audit entry fails like a deadlock victim's, as many times as told.</summary>
public sealed class FlakyRecords(IChangeSetStore inner) : IChangeSetStore
{
    public string? Event;
    public int Failures, Failed;
    public string SourceId => inner.SourceId;
    public Task InsertAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct) => inner.InsertAsync(c, a, e, ct);
    public Task<bool> TryInsertWithAsync(ChangeSet c, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, ChangeSet o, long v, AuditDraft oa, IReadOnlyList<ChangeSetEvent> oe, CancellationToken ct) => inner.TryInsertWithAsync(c, a, e, o, v, oa, oe, ct);
    public Task<bool> TryUpdateAsync(ChangeSet n, long v, AuditDraft a, IReadOnlyList<ChangeSetEvent> e, CancellationToken ct)
    {
        if (a.Event != Event || Failed >= Failures) return inner.TryUpdateAsync(n, v, a, e, ct);
        Failed++;
        throw new InvalidOperationException("An exception has been raised that is likely due to a transient failure.", new TimeoutException("deadlock victim")); // as EF wraps it without a retrying strategy
    }
    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> s, int l, CancellationToken ct) => inner.ListAsync(s, l, ct);
    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct) => inner.ListPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int l, CancellationToken ct) => inner.ListDueAsync(now, l, ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid id, CancellationToken ct) => inner.GetAuditAsync(id, ct);
    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long after, int l, CancellationToken ct) => inner.GetAuditAfterAsync(after, l, ct);
    public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
    public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct) => inner.GetAuditPageAsync(q, ct);
    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid id, long after, CancellationToken ct) => inner.GetEventsAsync(id, after, ct);
    public Task<IReadOnlyList<SuggestionCount>> CountSuggestionsAsync(SuggestionCountQuery q, CancellationToken ct) => inner.CountSuggestionsAsync(q, ct);
}

/// <summary>
/// A write that only records what happened (a failed attempt, a terminal state) may itself meet a deadlock. It is tried again a
/// few times; if it still cannot be written, the suggestion is exactly as it was, appliable again, and the caller is told it is
/// busy - never by a raw exception of the database, and never with half an audit entry.
/// </summary>
[Collection("sqlite-db")]
public class BookkeepingOnEveryProvider(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya"), Jordan = Principal.Human("jordan");

    private sealed record Rig(Shop Shop, FlakyRecords Flaky, IChangeSetStore Real, WhenTheOrderIsWritten Inside);

    private Rig Make(Provider p)
    {
        var inside = new WhenTheOrderIsWritten();
        FlakyRecords? flaky = null;
        IChangeSetStore? real = null;
        var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), interceptor: inside, extra: s =>
            s.AddSingleton<IChangeSetStore>(sp => flaky = new FlakyRecords(real = ActivatorUtilities.CreateInstance<EfChangeSetStore<ShopDb>>(sp))));
        _ = shop.Vetoable; // built: the service writes through the flaky store
        return new Rig(shop, flaky!, real!, inside);
    }

    private static async Task<ChangeSet> ApprovedHold(Rig r, int order)
    {
        var cs = await r.Shop.Vetoable.ProposeAsync(r.Shop.Actions.Call("orders.hold", new { orderId = order, note = "n" }), Jordan, InitiatorKind.Human);
        return await r.Shop.Vetoable.ApproveAsync(cs.Id, Priya);
    }

    private static (ChangeSetStatus, long, int, string?) Same(ChangeSet? cs) => (cs!.Status, cs.Version, cs.Attempts, cs.StatusReason);

    private static async Task Intact(Rig r, Guid id)
    {
        var verify = await AuditVerifier.VerifyAsync(r.Real, (await r.Real.GetAsync(id, default))!, default);
        Assert.True(verify.Intact, string.Join("; ", verify.Problems.Select(x => x.Text)));
        Assert.True((await AuditVerifier.VerifyAllAsync(r.Real, default)).Intact);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_deadlock_while_recording_a_retry_is_tried_again_and_the_attempt_is_recorded_once(Provider p)
    {
        var r = Make(p);
        await using var _ = r.Shop;
        var cs = await ApprovedHold(r, 1048);
        r.Inside.Then = () => throw new TimeoutException("deadlock victim"); // the apply itself: a passing failure
        (r.Flaky.Event, r.Flaky.Failures) = ("ApplyRetryScheduled", 2);       // and then the write that records it, twice

        var ex = await Assert.ThrowsAsync<VetoableTransientException>(() => r.Shop.Vetoable.ApplyAsync(cs.Id, Priya)); // before: the store's own InvalidOperationException
        Assert.Contains("stays approved and will be retried", ex.Message);
        Assert.Equal(2, r.Flaky.Failed);
        var stored = (await r.Real.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Approved, 1, cs.Version + 1), (stored.Status, stored.Attempts, stored.Version));
        Assert.Equal(["Proposed", "Approved", "ApplyRetryScheduled"], (await r.Real.GetAuditAsync(cs.Id, default)).Select(e => e.Event)); // once
        await Intact(r, cs.Id);
        Assert.Equal(ChangeSetStatus.Applied, (await r.Shop.Vetoable.ApplyAsync(cs.Id, Priya)).Status);
        await Intact(r, cs.Id);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task When_the_record_cannot_be_written_at_all_the_suggestion_is_as_it_was_and_the_caller_is_told_it_is_busy(Provider p)
    {
        var r = Make(p);
        await using var _ = r.Shop;
        var cs = await ApprovedHold(r, 1048);
        r.Inside.Then = () => throw new TimeoutException("deadlock victim");
        (r.Flaky.Event, r.Flaky.Failures) = ("ApplyRetryScheduled", int.MaxValue);

        var busy = await Assert.ThrowsAsync<VetoableTransientException>(() => r.Shop.Vetoable.ApplyAsync(cs.Id, Priya));
        Assert.Equal($"{cs.Id} is busy: nothing was changed. Try again in a moment.", busy.Message);
        Assert.Equal(ChangeSetService.RecordAttempts, r.Flaky.Failed); // a small, bounded number of tries
        Assert.Equal((ChangeSetStatus.Approved, cs.Version, 0, (string?)null), Same(await r.Real.GetAsync(cs.Id, default))); // the same version, no attempt counted
        Assert.Equal(["Proposed", "Approved"], (await r.Real.GetAuditAsync(cs.Id, default)).Select(e => e.Event)); // no entry, not half of one
        Assert.Equal("Delivered", r.Shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        await Intact(r, cs.Id);

        r.Flaky.Failures = 0; // the database is quiet again: appliable, as if nothing had happened
        Assert.Equal(ChangeSetStatus.Applied, (await r.Shop.Vetoable.ApplyAsync(cs.Id, Priya)).Status);
        Assert.Equal("OnHold", r.Shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        await Intact(r, cs.Id);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Marking_failed_and_a_late_failure_are_recorded_the_same_way(Provider p)
    {
        var r = Make(p);
        await using var _ = r.Shop;
        // Apply finds the approver's right gone: it marks the suggestion Failed, and that write meets the deadlock.
        var cs = await ApprovedHold(r, 1048);
        r.Shop.Auth.NoApprove.Add("priya");
        (r.Flaky.Event, r.Flaky.Failures) = ("Failed", int.MaxValue);
        await Assert.ThrowsAsync<VetoableTransientException>(() => r.Shop.Vetoable.ApplyAsync(cs.Id));
        Assert.Equal((ChangeSetStatus.Approved, cs.Version, 0, (string?)null), Same(await r.Real.GetAsync(cs.Id, default))); // still Approved: not half failed
        (r.Flaky.Failures, r.Flaky.Failed) = (2, 0);
        Assert.Equal(ChangeSetStatus.Failed, (await r.Shop.Vetoable.ApplyAsync(cs.Id)).Status); // tried again inside, then recorded
        Assert.Equal(["Proposed", "Approved", "Failed"], (await r.Real.GetAuditAsync(cs.Id, default)).Select(e => e.Event));
        await Intact(r, cs.Id);

        // A dry run that reached outside after it ended (FailLateAsync): the same write.
        r.Shop.Auth.NoApprove.Clear();
        var late = await r.Shop.Vetoable.ProposeAsync(r.Shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);
        (r.Flaky.Failures, r.Flaky.Failed) = (3, 0);
        await r.Shop.Vetoable.FailLateAsync(late.Id, "It tried to reach another system after the run ended.");
        Assert.Equal(ChangeSetStatus.Failed, (await r.Real.GetAsync(late.Id, default))!.Status);
        Assert.Equal(3, r.Flaky.Failed);
        await Intact(r, late.Id);
    }
}
