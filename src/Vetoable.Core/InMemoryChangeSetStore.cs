namespace Vetoable;

/// <summary>Reference store for tests and demos. Thread-safe.</summary>
public sealed class InMemoryChangeSetStore : IChangeSetStore, IAuditChainHeads, IInstructionIndex, IApplyClaims
{
    private readonly TimeSpan? writeDelay;

    public InMemoryChangeSetStore() { }

    /// <summary>For Vetoable's own tests: a delay before every write makes races real.</summary>
    internal InMemoryChangeSetStore(TimeSpan? writeDelay) => this.writeDelay = writeDelay;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, ChangeSet> _items = new();
    private readonly List<AuditEntry> _audit = new();
    private readonly List<ChangeSetEvent> _events = new();
    private readonly Dictionary<RecordRef, HashSet<Guid>> _records = new(); // ADR 0016 §1: written with the change, under the same lock


    public IReadOnlyList<ChangeSetEvent> Events { get { lock (_gate) return _events.ToList(); } }

    public async Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct)
    {
        await Delay(ct);
        lock (_gate)
        {
            if (!_items.TryAdd(changeSet.Id, changeSet)) throw new InvalidOperationException("Duplicate ChangeSet id.");
            Index(changeSet);
            Append(audit);
            _events.AddRange(events);
        }
    }

    public async Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events,
        ChangeSet other, long otherExpectedVersion, AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct)
    {
        await Delay(ct);
        lock (_gate)
        {
            if (!_items.TryGetValue(other.Id, out var current) || current.Version != otherExpectedVersion) return false;
            if (other.Version != otherExpectedVersion + 1) throw new InvalidOperationException("Version must grow by one.");
            if (!ChangeSetOrigin.Same(other.Origin, current.Origin)) throw new InvalidOperationException(ChangeSetOrigin.UnchangeableText);
            if (_items.ContainsKey(changeSet.Id)) throw new InvalidOperationException("Duplicate ChangeSet id.");
            _items[other.Id] = other;
            Index(other);
            Append(otherAudit);
            _events.AddRange(otherEvents);
            _items.Add(changeSet.Id, changeSet);
            Index(changeSet);
            Append(audit);
            _events.AddRange(events);
            return true;
        }
    }

    public Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct) =>
        UpdateAsync(next, expectedVersion, audit, events, null, ct);

    public Task<bool> TryUpdateAndClaimApplyAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset untilUtc, CancellationToken ct) =>
        UpdateAsync(next, expectedVersion, audit, events, untilUtc, ct);

    private async Task<bool> UpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset? applyHeldUntil, CancellationToken ct)
    {
        await Delay(ct);
        lock (_gate)
        {
            if (!_items.TryGetValue(next.Id, out var current) || current.Version != expectedVersion) return false;
            if (next.Version != expectedVersion + 1) throw new InvalidOperationException("Version must grow by one.");
            if (!ChangeSetOrigin.Same(next.Origin, current.Origin)) throw new InvalidOperationException(ChangeSetOrigin.UnchangeableText);
            _items[next.Id] = next;
            // A write of a new version ends the claim of the attempt before it; the approval that is applied at once takes the next one (ADR 0032).
            if (applyHeldUntil is { } until && next.Status == ChangeSetStatus.Approved) _applyHeldUntil[next.Id] = until; else _applyHeldUntil.Remove(next.Id);
            Index(next);
            Append(audit);
            _events.AddRange(events);
            return true;
        }
    }

    /// <summary>Who is applying what, until when (ADR 0032): one runner per suggestion, under the store's one lock.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _applyHeldUntil = new();

    public Task<bool> TryClaimApplyAsync(Guid id, long version, DateTimeOffset nowUtc, DateTimeOffset untilUtc, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_items.TryGetValue(id, out var current) || current.Version != version || current.Status != ChangeSetStatus.Approved) return Task.FromResult(false);
            if (_applyHeldUntil.TryGetValue(id, out var held) && IApplyClaims.Holds(held, nowUtc)) return Task.FromResult(false);
            _applyHeldUntil[id] = untilUtc;
            return Task.FromResult(true);
        }
    }

    public Task<DateTimeOffset?> GetApplyHeldUntilAsync(Guid id, DateTimeOffset nowUtc, CancellationToken ct)
    {
        lock (_gate)
            return Task.FromResult(_items.TryGetValue(id, out var current) && current.Status == ChangeSetStatus.Approved
                                   && _applyHeldUntil.TryGetValue(id, out var held) && IApplyClaims.Holds(held, nowUtc) ? held : (DateTimeOffset?)null);
    }

    public Task ReleaseApplyAsync(ChangeSet changeSet, DateTimeOffset untilUtc, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_applyHeldUntil.TryGetValue(changeSet.Id, out var held) && held == untilUtc) _applyHeldUntil.Remove(changeSet.Id);
            return Task.CompletedTask;
        }
    }

    public Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id));
    }

    public Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<ChangeSetEvent>>(_events
            .Where(e => e.Subject == changeSetId && e.Version > afterVersion).OrderBy(e => e.Version).ToList());
    }

    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<AuditEntry>>(_audit.ToList());
    }

    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<AuditEntry>>(_audit.Where(e => e.ChangeSetId == changeSetId).ToList());
    }

    public Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct) =>
        AuditPosition.FromLogAsync(GetAuditAsync(ct), afterSeq, limit);

    public Task<long> GetAuditHeadAsync(CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_audit.Count == 0 ? 0L : _audit[^1].Seq);
    }

    public Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<AuditEntry>>(_audit
            .Where(q.Matches)
            .Where(e => q.Record is null || _records.TryGetValue(q.Record, out var ids) && ids.Contains(e.ChangeSetId))
            .OrderBy(e => e.Seq).Take(q.Limit).ToList());
    }

    public Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<ChangeSet>>(_items.Values.Where(c => statuses.Contains(c.Status))
            .OrderByDescending(c => c.CreatedAtUtc).Take(limit).ToList());
    }

    public Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery q, CancellationToken ct)
    {
        var author = q.AuthorSubject?.Subject;
        if (q.AnyRecord?.Count > ChangeSetPageQuery.MaxAnyRecord) throw new ArgumentException($"At most {ChangeSetPageQuery.MaxAnyRecord} records.");
        lock (_gate) return Task.FromResult<IReadOnlyList<ChangeSet>>(_items.Values
            .Where(c => q.Statuses.Contains(c.Status))
            .Where(c => author is null || c.Author.Subject.Id == author.Id && c.Author.Subject.Kind == author.Kind)
            .Where(c => q.Record is null || _records.TryGetValue(q.Record, out var ids) && ids.Contains(c.Id))
            .Where(c => q.FromUtc is not { } from || c.CreatedAtUtc >= from)
            .Where(c => q.ToUtc is not { } to || c.CreatedAtUtc < to)
            .Where(c => q.AnyRecord is not { } any || any.Any(r => _records.TryGetValue(r, out var ids) && ids.Contains(c.Id)))
            .Where(c => q.ActionName is null || c.Action.ActionName == q.ActionName)
            .Where(c => q.AgentId is null || SuggestionCounts.AgentOf(c) == q.AgentId)
            .Where(c => !q.AgentsOnly || SuggestionCounts.AgentOf(c) is not null)
            .Where(c => !q.ExcludeTrial || !c.IsTrial)
            .Where(q.KeepsByInstruction)
            .Where(c => q.After is not { } a || c.CreatedAtUtc < a.CreatedAtUtc || c.CreatedAtUtc == a.CreatedAtUtc && c.Id.CompareTo(a.Id) > 0)
            .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id).Take(q.Limit).ToList());
    }

    public Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<ChangeSet>>(_items.Values
            .Where(c => c.Status is ChangeSetStatus.Pending or ChangeSetStatus.Approved && c.ExpiresAtUtc <= now
                        || c is { Status: ChangeSetStatus.Approved, ApplyRequested: true } && (c.NextAttemptAtUtc ?? DateTimeOffset.MinValue) <= now
                           && !(_applyHeldUntil.TryGetValue(c.Id, out var held) && IApplyClaims.Holds(held, now))) // not while a runner is applying it (ADR 0032)
            .OrderBy(c => c.ExpiresAtUtc).Take(limit).ToList());
    }

    public IReadOnlyList<ChangeSet> All()
    {
        lock (_gate) return _items.Values.ToList();
    }

    private void Index(ChangeSet cs)
    {
        foreach (var record in RecordRef.Of(cs))
        {
            if (!_records.TryGetValue(record, out var ids)) _records[record] = ids = new HashSet<Guid>();
            ids.Add(cs.Id);
        }
    }

    /// <summary>For the memory question store: a question and its Asked entry under this store's one lock (ADR 0023).</summary>
    internal T Locked<T>(Func<T> work) { lock (_gate) return work(); }

    /// <summary>Appends to a change set's chain; the caller holds <see cref="Locked"/>. False when there is no such change set.</summary>
    internal bool AppendLocked(AuditDraft d)
    {
        if (!_items.ContainsKey(d.ChangeSetId)) return false;
        Append(d);
        return true;
    }

    private void Append(AuditDraft d)
    {
        var seq = _audit.Count + 1;
        var prev = _audit.LastOrDefault(e => e.ChangeSetId == d.ChangeSetId)?.Hash ?? AuditChain.Genesis;
        _audit.Add(new AuditEntry(seq, d.ChangeSetId, d.Event, d.ActorId, d.AtUtc, d.PayloadJson, prev, AuditChain.Hash(prev, seq, d)) { HashVersion = AuditChain.Current });
        _heads[d.ChangeSetId] = new AuditChainHead(d.ChangeSetId, (_heads.TryGetValue(d.ChangeSetId, out var head) ? head.Entries : 0) + 1, seq);
    }

    private readonly Dictionary<Guid, AuditChainHead> _heads = new();

    public Task<AuditChainHead?> GetChainHeadAsync(Guid chainId, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_heads.GetValueOrDefault(chainId));
    }

    public Task<IReadOnlyList<AuditChainHead>> GetChainHeadsAsync(long afterLastSeq, int limit, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<AuditChainHead>>(_heads.Values.Where(h => h.LastSeq > afterLastSeq).OrderBy(h => h.LastSeq).Take(limit).ToList());
    }

    private Task Delay(CancellationToken ct) => writeDelay is { } d ? Task.Delay(d, ct) : Task.CompletedTask;
}

/// <summary>The clock of the machine. Named with the prefix because SystemClock is a type of several common libraries.</summary>
public sealed class VetoableSystemClock : IVetoableClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Default policy: Money and DecisionAboutPerson need two approvals, everything else one; 7 days to live.</summary>
public sealed class DefaultApprovalPolicy : IApprovalPolicy
{
    public ApprovalRequirement For(ActionCall action, Diff diff) => action.Category switch
    {
        ActionCategory.DecisionAboutPerson or ActionCategory.Money => new(2, TimeSpan.FromDays(7)),
        _ => new(1, TimeSpan.FromDays(7)),
    };
}
