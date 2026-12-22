using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// ChangeSets, audit and outbox in the app's database. Inside an apply it writes through the apply transaction's
/// DbContext (R4); otherwise it uses its own short transaction. Every update is CAS on Version (R5), audit in the same write (R7).
/// </summary>
internal sealed partial class EfChangeSetStore<TContext>(IServiceScopeFactory scopes, DirectEditWatch? directEdits = null) : IChangeSetStore, IApplyClaims where TContext : DbContext
{
    /// <summary>Enums as names: reordering an enum must never change the meaning of stored ChangeSets (B33).</summary>
    /// <summary>A stored ChangeSet read through any context of the app (the revert action reads it inside its own run).</summary>
    internal static ChangeSet FromRow(ChangeSetRow row) => JsonSerializer.Deserialize<ChangeSet>(row.Json, Json)!;

    /// <summary>The app's context, with Vetoable's tables in place (ADR 0011 §2).</summary>
    private static async Task<TContext> Ctx(AsyncServiceScope scope)
    {
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        await VetoableTables.EnsureAsync(ctx);
        return ctx;
    }

    private static readonly JsonSerializerOptions Json = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) =>
        WithContext(async ctx =>
        {
            directEdits?.Saw(changeSet); // ADR 0019 §4: an action of the app writes a direct-edit field
            ctx.Set<ChangeSetRow>().Add(new ChangeSetRow
            {
                Id = changeSet.Id, Version = changeSet.Version, Status = changeSet.Status.ToString(),
                Json = JsonSerializer.Serialize(changeSet, Json),
            }.Also(r => r.Fill(changeSet)));
            await IndexAsync(ctx, changeSet, isNew: true, ct);
            IndexInstructions(ctx, changeSet);
            await AppendAuditAsync(ctx, audit, ct);
            AddEvents(ctx, changeSet.Id, events);
            await ctx.SaveChangesAsync(ct);
            return true;
        }, ct);

    public Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events,
        ChangeSet other, long otherExpectedVersion, AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct) =>
        WithContext(async ctx =>
        {
            if (!await UpdateAsync(ctx, other, otherExpectedVersion, otherAudit, otherEvents, ct)) return false;
            ctx.Set<ChangeSetRow>().Add(new ChangeSetRow
            {
                Id = changeSet.Id, Version = changeSet.Version, Status = changeSet.Status.ToString(),
                Json = JsonSerializer.Serialize(changeSet, Json),
            }.Also(r => r.Fill(changeSet)));
            await IndexAsync(ctx, changeSet, isNew: true, ct);
            IndexInstructions(ctx, changeSet);
            await AppendAuditAsync(ctx, audit, ct);
            AddEvents(ctx, changeSet.Id, events);
            await ctx.SaveChangesAsync(ct);
            return true;
        }, ct);

    public Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) =>
        TryUpdateAsync(next, expectedVersion, audit, events, null, ct);

    private Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset? applyHeldUntil, CancellationToken ct) =>
        WithContext(async ctx =>
        {
            if (!await UpdateAsync(ctx, next, expectedVersion, audit, events, ct, applyHeldUntil)) return false;
            try { await ctx.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return false; }
            return true;
        }, ct);

    /// <summary>The CAS write of one ChangeSet with its audit and events, saved up to the audit; the caller saves the rest.</summary>
    /// <param name="applyHeldUntil">The writer applies it next and holds that apply until then, from this very write (ADR 0032).</param>
    private async Task<bool> UpdateAsync(DbContext ctx, ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct,
        DateTimeOffset? applyHeldUntil = null)
    {
        var row = await ctx.Set<ChangeSetRow>().SingleOrDefaultAsync(r => r.Id == next.Id, ct);
        if (row is null || row.Version != expectedVersion) return false;

        var becomesApplied = next.Status == ChangeSetStatus.Applied && row.Status != nameof(ChangeSetStatus.Applied); // not a mark on an applied one
        if (!ChangeSetOrigin.Same(FromRow(row).Origin, next.Origin)) throw new InvalidOperationException(ChangeSetOrigin.UnchangeableText); // set at creation only (ADR 0026 §5.4)
        row.Version = next.Version;
        row.Status = next.Status.ToString();
        row.Json = JsonSerializer.Serialize(next, Json);
        row.Fill(next); // a new version ends the claim of the attempt before it: the column is the schedule again
        if (applyHeldUntil is { } until && next.Status == ChangeSetStatus.Approved) row.ApplyDueAtTicks = ChangeSetRow.HeldUntil(until);
        try
        {
            // The first SaveChanges inside AppendAuditAsync already runs "UPDATE ... WHERE Version = expected".
            await AppendAuditAsync(ctx, audit, ct);
            await IndexAsync(ctx, next, isNew: false, ct);
            if (becomesApplied) AddOutbox(ctx, next);
            AddEvents(ctx, next.Id, events);
        }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }

    public async Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<OutboxRow>().AsNoTracking()
            .Where(o => o.ChangeSetId == changeSetId && o.Kind == OutboxRow.EventKind && o.Version > afterVersion)
            .OrderBy(o => o.Version).Select(o => o.PayloadJson).ToListAsync(ct);
        return rows.Select(ChangeSetEvent.FromCloudEvent).ToList();
    }

    public async Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct)
    {
        // Inside an apply (a revert reads its original): through the apply's transaction, like every write there (R4).
        if (AmbientApply.Context is { } applying)
            return await applying.Set<ChangeSetRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is { } inside ? FromRow(inside) : null;
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var row = await ctx.Set<ChangeSetRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        return row is null ? null : JsonSerializer.Deserialize<ChangeSet>(row.Json, Json);
    }

    public async Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var names = statuses.Select(s => s.ToString()).ToList();
        var rows = await ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => names.Contains(r.Status))
            .OrderByDescending(r => r.CreatedAtTicks).ThenBy(r => r.Id).Take(limit).ToListAsync(ct);
        return rows.Select(r => JsonSerializer.Deserialize<ChangeSet>(r.Json, Json)!).ToList();
    }

    public async Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var names = q.Statuses.Select(s => s.ToString()).ToList();
        var rows = ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => names.Contains(r.Status));
        if (q.AuthorSubject?.Subject is { } author)
        {
            var kind = author.Kind.ToString();
            rows = rows.Where(r => r.AuthorId == author.Id && r.AuthorKind == kind);
        }
        if (q.Record is { } record)
        {
            var (entity, key) = (record.Entity, record.Key);
            rows = rows.Where(r => ctx.Set<ChangeSetRecordRow>().Any(x => x.ChangeSetId == r.Id && x.Entity == entity && x.Key == key));
        }
        if (q.ActionName is { } action) rows = rows.Where(r => r.ActionName == action);
        if (q.AgentId is { } agentId) rows = rows.Where(r => r.AgentId == agentId);
        if (q.AgentsOnly) rows = rows.Where(r => r.AgentId != null);
        if (q.ExcludeTrial) rows = rows.Where(r => !r.IsTrial);
        if (q.ByInstruction)
        {
            if (q.InstructionSource is not { } source0 || q.InstructionId is not { } instruction0) throw new ArgumentException("An instruction filter needs both its source and its id.");
            var (source, instruction) = (ChangeSetPageQuery.Canonical(source0), ChangeSetPageQuery.Canonical(instruction0));
            rows = rows.Where(r => ctx.Set<ChangeSetInstructionRow>().Any(x => x.ChangeSetId == r.Id && x.Source == source && x.InstructionId == instruction));
        }
        if (q.FromUtc is { } lower) { var t = lower.UtcTicks; rows = rows.Where(r => r.CreatedAtTicks >= t); }
        if (q.ToUtc is { } upper) { var t = upper.UtcTicks; rows = rows.Where(r => r.CreatedAtTicks < t); }
        if (q.AnyRecord is { } any)
        {
            if (any.Count > ChangeSetPageQuery.MaxAnyRecord) throw new ArgumentException($"At most {ChangeSetPageQuery.MaxAnyRecord} records.");
            // One lookup per entity, (Entity = e AND Key IN keys), on the (Entity, Key) index; the change sets of all of them, once.
            var set = ctx.Set<ChangeSetRecordRow>().AsNoTracking();
            IQueryable<Guid>? ids = null;
            foreach (var group in any.GroupBy(r => r.Entity))
            {
                var (entity, keys) = (group.Key, group.Select(r => r.Key).Distinct().ToList());
                var one = set.Where(x => x.Entity == entity && keys.Contains(x.Key)).Select(x => x.ChangeSetId);
                ids = ids is null ? one : ids.Union(one);
            }
            rows = ids is null ? rows.Where(r => false) : rows.Where(r => ids.Contains(r.Id));
        }
        if (q.After is { } after)
        {
            // The same comparison as the ORDER BY, in the database: its own order of ids is kept on every provider.
            var (t, id) = (after.CreatedAtUtc.UtcTicks, after.Id);
            rows = rows.Where(r => r.CreatedAtTicks < t || r.CreatedAtTicks == t && r.Id.CompareTo(id) > 0);
        }
        var page = await rows.OrderByDescending(r => r.CreatedAtTicks).ThenBy(r => r.Id).Take(q.Limit).ToListAsync(ct);
        return page.Select(FromRow).ToList();
    }

    /// <summary>One grouped read by agent, action and status, on the (ActionName, CreatedAt) and (AgentId, CreatedAt) indexes (ADR 0024). With an action or agent filter it seeks the new index; the unfiltered count is a range scan with row lookups.</summary>
    public async Task<IReadOnlyList<SuggestionCount>> CountSuggestionsAsync(SuggestionCountQuery q, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var (from, to) = (q.FromUtc.UtcTicks, q.ToUtc.UtcTicks);
        // A take-back is a person's own change (no agent), so AgentId filters it out.
        var rows = ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => r.AgentId != null && r.CreatedAtTicks >= from && r.CreatedAtTicks < to);
        if (q.ActionName is { } action) rows = rows.Where(r => r.ActionName == action);
        if (q.AgentId is { } agent) rows = rows.Where(r => r.AgentId == agent);
        if (!q.IncludeTrial) rows = rows.Where(r => !r.IsTrial);
        var groups = await rows.GroupBy(r => new { r.AgentId, r.ActionName, r.Status }).Select(g => new { g.Key.AgentId, g.Key.ActionName, g.Key.Status, N = g.Count() }).ToListAsync(ct);
        return groups.Select(g => new SuggestionCount(g.AgentId!, g.ActionName, Enum.Parse<ChangeSetStatus>(g.Status), g.N)).ToList();
    }

    public async Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var t = now.UtcTicks;
        string pending = nameof(ChangeSetStatus.Pending), approved = nameof(ChangeSetStatus.Approved);
        var notBelievedBelow = -(now + IApplyClaims.LongestHeld).UtcTicks;
        var rows = await ctx.Set<ChangeSetRow>().AsNoTracking()
            // Due: the schedule's time has come (0 or more), or a claim no longer holds (below zero: minus its time, ADR 0032) -
            // it ran out, or it is further away than a claim is believed. A claim that holds is a runner applying it now: not listed.
            .Where(r => (r.Status == pending || r.Status == approved) && r.ExpiresAtTicks <= t
                        || r.Status == approved && r.ApplyDueAtTicks != null && r.ApplyDueAtTicks <= t && (r.ApplyDueAtTicks >= -t || r.ApplyDueAtTicks < notBelievedBelow))
            .OrderBy(r => r.ExpiresAtTicks).ThenBy(r => r.Id).Take(limit).ToListAsync(ct);
        var due = new List<ChangeSet>();
        foreach (var row in rows)
        {
            var cs = FromRow(row);
            if (row.ApplyDueAtTicks is < 0 and var left && row.Status == approved && !ChangeSetRow.Holds(left, now)) // not one that holds on a suggestion past its time to live
            {
                // What a runner that died left behind: the column goes back to the schedule (only if it is still that claim), so a
                // suggestion that waits for a person to press Apply is not found here again every round until it expires.
                var (id, schedule) = (row.Id, ChangeSetRow.Schedule(cs));
                await ctx.Set<ChangeSetRow>().Where(r => r.Id == id && r.ApplyDueAtTicks == left).ExecuteUpdateAsync(s => s.SetProperty(r => r.ApplyDueAtTicks, schedule), ct);
                if (row.ExpiresAtTicks > t && !(schedule <= t)) continue; // nothing for the sweeper to do with it
            }
            due.Add(cs);
        }
        return due;
    }

    /// <summary>
    /// One statement, so one winner on every provider: the row is claimed only where it is still this version, still Approved
    /// and not held by a claim (one that has time left, and not more than is believed). It moves no version and writes no
    /// entry: the apply's own last write still compares the version it read (ADR 0032).
    /// </summary>
    public async Task<bool> TryClaimApplyAsync(Guid id, long version, DateTimeOffset nowUtc, DateTimeOffset untilUtc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var approved = nameof(ChangeSetStatus.Approved);
        long? claim = ChangeSetRow.HeldUntil(untilUtc);
        // Read first: a late runner writes nothing, so it does not wait for the writer's lock (SQLite has one writer, and the
        // runner that has the claim holds it for the whole apply).
        if (await ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Version, r.Status, r.ApplyDueAtTicks }).SingleOrDefaultAsync(ct) is not { } seen
            || seen.Version != version || seen.Status != approved || ChangeSetRow.Holds(seen.ApplyDueAtTicks, nowUtc)) return false;
        // A claim is minus its time. Held: below minus now (time left) and not below minus the longest time a claim is believed.
        long expiredFrom = -nowUtc.UtcTicks, notBelievedBelow = -(nowUtc + IApplyClaims.LongestHeld).UtcTicks;
        // False also when this very statement was sent twice (the app's execution strategy tried again after a commit whose
        // answer was lost) and the claim on the row is the caller's own: two runners can ask for the same end time, so the value
        // does not say whose it is. The caller then waits for a claim nobody uses to run out - the safe mistake of the two.
        return await ctx.Set<ChangeSetRow>()
            .Where(r => r.Id == id && r.Version == version && r.Status == approved
                        && (r.ApplyDueAtTicks == null || r.ApplyDueAtTicks >= expiredFrom || r.ApplyDueAtTicks < notBelievedBelow))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ApplyDueAtTicks, claim), ct) == 1;
    }

    public async Task<DateTimeOffset?> GetApplyHeldUntilAsync(Guid id, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var approved = nameof(ChangeSetStatus.Approved);
        var due = await ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => r.Id == id && r.Status == approved).Select(r => r.ApplyDueAtTicks).SingleOrDefaultAsync(ct);
        return ChangeSetRow.Holds(due, nowUtc) ? new DateTimeOffset(-due!.Value, TimeSpan.Zero) : null;
    }

    public Task<bool> TryUpdateAndClaimApplyAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset untilUtc, CancellationToken ct) =>
        TryUpdateAsync(next, expectedVersion, audit, events, untilUtc, ct);

    /// <summary>Only the claim that is still this runner's: the column goes back to the suggestion's schedule.</summary>
    public async Task ReleaseApplyAsync(ChangeSet changeSet, DateTimeOffset untilUtc, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var (id, claim, schedule) = (changeSet.Id, ChangeSetRow.HeldUntil(untilUtc), ChangeSetRow.Schedule(changeSet));
        await ctx.Set<ChangeSetRow>().Where(r => r.Id == id && r.ApplyDueAtTicks == claim)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ApplyDueAtTicks, schedule), ct);
    }

    /// <summary>
    /// The records the ChangeSet touches, in its own write (ADR 0016 §1): at insert from the diff; later only when it carries the
    /// diff of its apply (real keys), adding the ones not there yet.
    /// </summary>
    private async Task IndexAsync(DbContext ctx, ChangeSet cs, bool isNew, CancellationToken ct)
    {
        if (!isNew && cs.AppliedDiff is null) return;
        var records = RecordRef.Of(cs);
        // Said, not silent (review E2-4): the change is kept, but the record filter will not find it by this row.
        if (RecordRef.TooLong(cs).FirstOrDefault() is { } skipped && Health() is { } health)
            health.WarnOnce($"record-key:{skipped.Entity}", $"A key of {skipped.Entity} is longer than {RecordRef.MaxKeyLength} characters: changes to such rows " +
                "are not in the record index, so a record's badge and history miss them (ADR 0016, written limits).");
        if (!isNew)
        {
            var id = cs.Id;
            var known = (await ctx.Set<ChangeSetRecordRow>().AsNoTracking().Where(r => r.ChangeSetId == id)
                .Select(r => new { r.Entity, r.Key }).ToListAsync(ct)).Select(r => new RecordRef(r.Entity, r.Key)).ToHashSet();
            records = records.Where(r => !known.Contains(r)).ToList();
        }
        foreach (var r in records)
            ctx.Set<ChangeSetRecordRow>().Add(new ChangeSetRecordRow { ChangeSetId = cs.Id, Entity = r.Entity, Key = r.Key });
    }

    /// <summary>The instructions of the suggestion's Origin, in the write that inserts it (ADR 0026 point 31); Origin never changes, so never again.</summary>
    private void IndexInstructions(DbContext ctx, ChangeSet cs)
    {
        // Lower case and one row per (source, id, version) however the refs were spelled: SQL Server's case-insensitive collations would otherwise collide on the key.
        foreach (var i in (cs.Origin.Instructions ?? []).Where(i => ChangeSetPageQuery.IsIndexable(i.Source, i.Id)).Select(i => (Source: ChangeSetPageQuery.Canonical(i.Source), Id: ChangeSetPageQuery.Canonical(i.Id), i.Version)).Distinct())
            ctx.Set<ChangeSetInstructionRow>().Add(new ChangeSetInstructionRow { ChangeSetId = cs.Id, Source = i.Source, InstructionId = i.Id, Version = i.Version });
        if ((cs.Origin.Instructions ?? []).Any(i => !ChangeSetPageQuery.IsIndexable(i.Source, i.Id)))
            Health()?.WarnOnce("instruction-unindexable", "A suggestion carries an instruction whose source or id cannot be in the instruction index (more than 64 or 256 characters, or not letters, digits and . _ : -): " +
                "a list by instruction misses it (ADR 0026 point 31). The agent drops such a part; this came from the server's own code.");
    }

    private VetoableHealth? Health()
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<VetoableHealth>();
    }

    internal async Task<bool> WithContext(Func<DbContext, Task<bool>> work, CancellationToken ct)
    {
        if (AmbientApply.Context is { } ambient) return await work(ambient);

        // Inside the context's execution strategy (EnableRetryOnFailure, A23): each attempt is a fresh scope and transaction.
        await using var strategyScope = scopes.CreateAsyncScope();
        var strategy = strategyScope.ServiceProvider.GetRequiredService<TContext>().Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var ctx = await Ctx(scope);
            await using var tx = await ctx.Database.BeginTransactionAsync(ct);
            var ok = await work(ctx);
            if (ok) await tx.CommitAsync(ct); else await tx.RollbackAsync(ct);
            return ok;
        });
    }

    /// <summary>
    /// Seq is assigned by the database; the hash covers the Seq, so we insert first, then seal the hash in the same transaction.
    /// The chain is per ChangeSet. The change set's row is written first (a transition's CAS update, or the lock a question
    /// takes, ADR 0023), so its lock is held before the entry is inserted and the previous hash is read: two appends to one
    /// chain - a decision and a question at once - take turns and never fork it.
    /// </summary>
    internal static async Task AppendAuditAsync(DbContext ctx, AuditDraft d, CancellationToken ct)
    {
        await ctx.SaveChangesAsync(ct); // the change set's row first: its lock (and a transition's CAS) before the chain moves
        var counted = await CountInHeadAsync(ctx, d.ChangeSetId, ct); // then the chain's head: counted in SQL, and its row lock makes appends to one chain take turns
        var row = new AuditRow
        {
            ChangeSetId = d.ChangeSetId, Event = d.Event, ActorId = d.ActorId, AtUtc = d.AtUtc, AtTicks = d.AtUtc.UtcTicks,
            PayloadJson = d.PayloadJson, PrevHash = "", Hash = "", HashVersion = AuditChain.Current,
        };
        ctx.Set<AuditRow>().Add(row);
        await ctx.SaveChangesAsync(ct);
        var (id, seq) = (d.ChangeSetId, row.Seq);
        var prev = await ctx.Set<AuditRow>().Where(a => a.ChangeSetId == id && a.Seq < seq)
            .OrderByDescending(a => a.Seq).Select(a => a.Hash).FirstOrDefaultAsync(ct) ?? AuditChain.Genesis;
        (row.PrevHash, row.Hash) = (prev, AuditChain.Hash(row.HashVersion, prev, row.Seq, d));
        await EndHeadAtAsync(ctx, id, seq, counted, ct); // the head ends at this entry, in the same write (ADR 0029 §9)
    }

    /// <summary>Events go to the outbox with the ChangeSet's write (ADR 0005 §1); the dispatcher delivers them.</summary>
    private static void AddEvents(DbContext ctx, Guid changeSetId, IReadOnlyList<ChangeSetEvent> events)
    {
        foreach (var e in events)
            ctx.Set<OutboxRow>().Add(new OutboxRow
            {
                Id = e.Id, ChangeSetId = changeSetId, Kind = OutboxRow.EventKind, Description = e.Type, PayloadJson = e.ToCloudEvent(),
                Version = long.Parse(e.Id[(e.Id.LastIndexOf(':') + 1)..]),
                Position = long.Parse(e.Id[(e.Id.LastIndexOf(':') + 1)..]) * OutboxRow.PositionsPerVersion,
            });
    }

    private static void AddOutbox(DbContext ctx, ChangeSet cs)
    {
        var effects = (cs.AppliedDiff ?? cs.Diff).Effects;
        for (var i = 0; i < effects.Count; i++)
        {
            var e = effects[i];
            ctx.Set<OutboxRow>().Add(new OutboxRow
            {
                Id = $"{cs.Id:N}:{i}", ChangeSetId = cs.Id, Kind = e.Kind, Description = e.Description, PayloadJson = e.PayloadJson, Version = cs.Version,
                Position = cs.Version * OutboxRow.PositionsPerVersion + 1 + i,
            });
        }
    }
}

internal static class ObjectExtensions
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
