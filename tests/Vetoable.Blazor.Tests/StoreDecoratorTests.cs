using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>
/// docs/extending.md, "Wrapping the store": the adapter's store is internal, so an app that wants its own code around the store
/// decorates the registration AddVetoable made. This project sees no internals of the core or of the adapter, so what compiles
/// here is what an app can write. The tests prove the two things the page says: a decorator that forwards the store's optional
/// interfaces keeps the audit verification whole, and one that does not is not refused: its head and copy checks are silently
/// skipped.
/// </summary>
public class StoreDecoratorTests
{
    /// <summary>The snippet of docs/extending.md (DocsTests compares the page with these lines): wrap whatever AddVetoable registered, however it registered it.</summary>
    private static void DecorateStore(IServiceCollection services, Func<IChangeSetStore, IChangeSetStore> wrap)
    {
        // snippet: decorate-store
        var made = services.Last(d => d.ServiceType == typeof(IChangeSetStore));
        services.Replace(ServiceDescriptor.Singleton<IChangeSetStore>(sp => wrap(
            made.ImplementationInstance as IChangeSetStore
            ?? (IChangeSetStore)(made.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, made.ImplementationType!)))));
        // end snippet
    }

    private static Shop ShopWith(Func<IChangeSetStore, IChangeSetStore> wrap) => new(autoApply: false, extra: s => DecorateStore(s, wrap));

    private static Task<ChangeSet> Propose(Shop shop, int order = 1049) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = order, amount = 20m, reason = "damaged" }), Principal.Human("jordan"), InitiatorKind.Human);

    private static async Task Db(Shop shop, Func<ShopDb, Task> work)
    {
        using var scope = shop.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<ShopDb>());
    }

    [Fact]
    public async Task The_registration_can_be_decorated_with_public_API_and_every_write_passes_through_the_decorator()
    {
        ForwardingStore? mine = null;
        await using var shop = ShopWith(inner => mine = new ForwardingStore(inner));

        var cs = await Propose(shop);
        await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("nora"));

        Assert.Same(mine, shop.Services.GetRequiredService<IChangeSetStore>());
        Assert.Equal(1, mine!.Inserts);
        Assert.True(mine.Updates >= 1, "the approval did not go through the decorator");
        Assert.NotNull(await mine.GetAsync(cs.Id, default));
        Assert.True((await AuditVerifier.VerifyAllAsync(mine, default)).Intact);
        // The adapter's own store names the database; a decorator that forwards SourceId shares the events stream's partition with it.
        Assert.Equal(mine.Inner.SourceId, mine.SourceId);
        Assert.NotEqual(mine.Inner.SourceId, ((IChangeSetStore)new BareStore(mine.Inner)).SourceId);
    }

    [Fact]
    public async Task A_forwarding_decorator_keeps_the_copy_check_and_a_bare_one_silently_loses_it()
    {
        ForwardingStore? mine = null;
        await using var shop = ShopWith(inner => mine = new ForwardingStore(inner));
        var cs = await Propose(shop);

        // The stored suggestion and its chain are untouched; only the column the lists search by says another action.
        await Db(shop, db => db.Set<ChangeSetRow>().Where(r => r.Id == cs.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.ActionName, "orders.delete")));

        var whole = await AuditVerifier.VerifyAsync(mine!, cs, default);
        Assert.False(whole.Intact);
        Assert.Contains(whole.Problems, p => p.ChangeSetId == cs.Id);
        Assert.False((await AuditVerifier.VerifyAllAsync(mine!, default)).Intact);

        var bare = new BareStore(mine!.Inner);
        Assert.True((await AuditVerifier.VerifyAsync(bare, cs, default)).Intact, "a decorator without IStoredCopies is expected to miss this: if it no longer does, the page's warning can go");
    }

    [Fact]
    public async Task A_forwarding_decorator_keeps_the_head_check_and_a_bare_one_silently_loses_it()
    {
        ForwardingStore? mine = null;
        await using var shop = ShopWith(inner => mine = new ForwardingStore(inner));
        var kept = await Propose(shop);
        var removed = await Propose(shop, order: 1048);

        // A whole suggestion taken out, with its chain: only the chain's head still says it was there.
        await Db(shop, async db =>
        {
            await db.Set<AuditRow>().Where(a => a.ChangeSetId == removed.Id).ExecuteDeleteAsync();
            await db.Set<ChangeSetRecordRow>().Where(r => r.ChangeSetId == removed.Id).ExecuteDeleteAsync();
            await db.Set<ChangeSetRow>().Where(r => r.Id == removed.Id).ExecuteDeleteAsync();
        });

        var whole = await AuditVerifier.VerifyAllAsync(mine!, default);
        Assert.False(whole.Intact);
        Assert.Contains(whole.Problems, p => p.ChangeSetId == removed.Id && p.Code == AuditProblem.EntriesMissing);
        Assert.DoesNotContain(whole.Problems, p => p.ChangeSetId == kept.Id);

        Assert.True((await AuditVerifier.VerifyAllAsync(new BareStore(mine!.Inner), default)).Intact, "a decorator without IAuditChainHeads is expected to miss this: if it no longer does, the page's warning can go");
    }

    /// <summary>
    /// ADR 0032: one runner applies a suggestion at a time only if the registered store answers IApplyClaims. A forwarding decorator
    /// keeps that; a bare one turns it off - and this one loss is said: a warning when background work starts.
    /// </summary>
    [Fact]
    public async Task A_forwarding_decorator_keeps_the_apply_claims_and_a_bare_one_is_named_at_startup()
    {
        ForwardingStore? mine = null;
        await using var shop = new Shop(autoApply: false, extra: s => { DecorateStore(s, inner => mine = new ForwardingStore(inner)); s.AddVetoableBackground<ShopDb>(); });
        _ = shop.Services.GetRequiredService<VetoableSweeper>(); // background work starts
        Assert.DoesNotContain(shop.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("IApplyClaims"));
        var cs = await shop.Vetoable.ApproveAsync((await Propose(shop)).Id, Principal.Human("nora"));
        cs = await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        var now = DateTimeOffset.UtcNow;
        Assert.True(await mine!.TryClaimApplyAsync(cs.Id, cs.Version, now, now.AddMinutes(2), default));
        Assert.Equal(now.AddMinutes(2), await ((IApplyClaims)mine.Inner).GetApplyHeldUntilAsync(cs.Id, now, default)); // it reached the adapter's store
        Assert.False(await mine.TryClaimApplyAsync(cs.Id, cs.Version, now, now.AddMinutes(2), default)); // a second runner is refused through the decorator too

        await using var bare = new Shop(autoApply: false, extra: s => { DecorateStore(s, inner => new BareStore(inner)); s.AddVetoableBackground<ShopDb>(); });
        _ = bare.Services.GetRequiredService<VetoableSweeper>();
        Assert.Contains(bare.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("BareStore") && w.Contains("IApplyClaims"));
    }

    /// <summary>Every member of the contract, forwarded: used by both decorators so neither can forget one.</summary>
    private abstract class Forwarder(IChangeSetStore inner)
    {
        public IChangeSetStore Inner => inner;
        public int Inserts, Updates;

        public Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct)
        {
            Interlocked.Increment(ref Inserts);
            return inner.InsertAsync(changeSet, audit, events, ct);
        }

        public Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct)
        {
            Interlocked.Increment(ref Updates);
            return inner.TryUpdateAsync(next, expectedVersion, audit, events, ct);
        }

        public Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, ChangeSet other, long otherExpectedVersion,
            AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct) =>
            inner.TryInsertWithAsync(changeSet, audit, events, other, otherExpectedVersion, otherAudit, otherEvents, ct);

        public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct) => inner.ListAsync(statuses, limit, ct);
        public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery query, CancellationToken ct) => inner.ListPageAsync(query, ct);
        public Task<IReadOnlyList<SuggestionCount>> CountSuggestionsAsync(SuggestionCountQuery query, CancellationToken ct) => inner.CountSuggestionsAsync(query, ct);
        public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct) => inner.ListDueAsync(now, limit, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct) => inner.GetAuditAsync(ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct) => inner.GetAuditAsync(changeSetId, ct);
        public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery query, CancellationToken ct) => inner.GetAuditPageAsync(query, ct);
        public Task<long> GetAuditHeadAsync(CancellationToken ct) => inner.GetAuditHeadAsync(ct);
        public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct) => inner.GetEventsAsync(changeSetId, afterVersion, ct);
        public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct) => inner.GetAuditAfterAsync(afterSeq, limit, ct);
    }

    /// <summary>What the page asks for: the store's members, SourceId, and the three optional interfaces, each answered by the inner store.</summary>
    private sealed class ForwardingStore(IChangeSetStore inner) : Forwarder(inner), IChangeSetStore, IAuditChainHeads, IStoredCopies, IInstructionIndex, IApplyClaims
    {
        // One runner applies a suggestion at a time (ADR 0032): all four, to the inner store. A store with no claims never has one.
        public Task<bool> TryClaimApplyAsync(Guid id, long version, DateTimeOffset nowUtc, DateTimeOffset untilUtc, CancellationToken ct) =>
            Inner is IApplyClaims claims ? claims.TryClaimApplyAsync(id, version, nowUtc, untilUtc, ct) : Task.FromResult(true);

        public Task<bool> TryUpdateAndClaimApplyAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset untilUtc, CancellationToken ct)
        {
            Interlocked.Increment(ref Updates);
            return Inner is IApplyClaims claims ? claims.TryUpdateAndClaimApplyAsync(next, expectedVersion, audit, events, untilUtc, ct) : Inner.TryUpdateAsync(next, expectedVersion, audit, events, ct);
        }

        public Task ReleaseApplyAsync(ChangeSet changeSet, DateTimeOffset untilUtc, CancellationToken ct) =>
            Inner is IApplyClaims claims ? claims.ReleaseApplyAsync(changeSet, untilUtc, ct) : Task.CompletedTask;

        public Task<DateTimeOffset?> GetApplyHeldUntilAsync(Guid id, DateTimeOffset nowUtc, CancellationToken ct) =>
            Inner is IApplyClaims claims ? claims.GetApplyHeldUntilAsync(id, nowUtc, ct) : Task.FromResult<DateTimeOffset?>(null);

        public string SourceId => Inner.SourceId;

        public Task<AuditChainHead?> GetChainHeadAsync(Guid chainId, CancellationToken ct) =>
            Inner is IAuditChainHeads heads ? heads.GetChainHeadAsync(chainId, ct) : Task.FromResult<AuditChainHead?>(null);

        public Task<IReadOnlyList<AuditChainHead>> GetChainHeadsAsync(long afterLastSeq, int limit, CancellationToken ct) =>
            Inner is IAuditChainHeads heads ? heads.GetChainHeadsAsync(afterLastSeq, limit, ct) : Task.FromResult<IReadOnlyList<AuditChainHead>>([]);

        public Task<IReadOnlyList<StoredCopyProblem>> CheckCopiesAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct) =>
            Inner is IStoredCopies copies ? copies.CheckCopiesAsync(changeSetIds, ct) : Task.FromResult<IReadOnlyList<StoredCopyProblem>>([]);
    }

    /// <summary>The mistake: the store's own members only. It compiles and works, and the verification checks less without saying so.</summary>
    private sealed class BareStore(IChangeSetStore inner) : Forwarder(inner), IChangeSetStore;
}
