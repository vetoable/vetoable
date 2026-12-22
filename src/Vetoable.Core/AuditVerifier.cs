namespace Vetoable;

/// <summary>Why the audit log is not intact. <see cref="Code"/> is stable (windows translate by it); <see cref="Text"/> is for people.</summary>
public sealed record AuditProblem(string Code, Guid ChangeSetId, long? Seq, string Text)
{
    public const string EntryChanged = "entry-changed", EntriesMissing = "entries-missing", EntryWithoutChange = "entry-without-change";

    /// <summary>An entry states a hash version this library does not know; a chain's version went down (ADR 0029 §1).</summary>
    public const string UnknownVersion = "unknown-version", VersionWentBack = "version-went-back";

    /// <summary>An intact chain holds an event this version does not know (a later version wrote it): the suggestion cannot be compared with it. Not tampering.</summary>
    public const string UnknownEvent = "unknown-event";

    /// <summary>The chain is intact, but the stored suggestion is not the one it describes (ADR 0029 §9): <see cref="Element"/> says which part.</summary>
    public const string SuggestionChanged = "suggestion-changed";

    /// <summary>With <see cref="SuggestionChanged"/>: one of <see cref="AuditElement"/> ("diff", "status", "approvals", "appliedDiff", "origin", ...).</summary>
    public string? Element { get; init; }
}

/// <summary>One entry as verify saw it: ok, broken (changed after it was written) or unchecked (after a break in its chain).</summary>
public sealed record AuditEntryState(long Seq, string State)
{
    public const string Ok = "ok", Broken = "broken", Unchecked = "unchecked";
}

/// <summary>The answer of a verify (ADR 0016 §4). <see cref="Entries"/> are given for one change, not for the whole log.</summary>
public sealed record AuditVerifyResult(bool Intact, long Checked, long? FirstBroken, IReadOnlyList<AuditProblem> Problems, IReadOnlyList<AuditEntryState> Entries);

/// <summary>
/// Verifies the hash chain (ADR 0016 §4) and that each stored suggestion is the one its chain describes (ADR 0029 §9): of one
/// ChangeSet, or of the whole log in one pass over pages - the chains are per ChangeSet, so the pass keeps each chain's last
/// hash, its length and a few facts, never the whole log. What it cannot catch without an anchor outside the store: a ChangeSet
/// deleted with all its entries, or a suggestion rewritten together with every hash of its chain by someone with write access.
/// </summary>
public static class AuditVerifier
{
    public const int Page = 500;

    public static AuditVerifyResult Verify(ChangeSet cs, IReadOnlyList<AuditEntry> chain)
    {
        var walk = new Walk();
        foreach (var e in chain.OrderBy(e => e.Seq)) walk.Add(e);
        var states = chain.OrderBy(e => e.Seq).Select(e => new AuditEntryState(e.Seq, walk.StateOf(e))).ToList();
        var problems = walk.Problems.ToList();
        var transitions = chain.Count(e => !AuditEvents.MovesNoVersion(e.Event)); // a question is in the chain but moves no version (ADR 0023)
        if (walk.Broken.Count == 0 && transitions != cs.Version)
            problems.Add(new(AuditProblem.EntriesMissing, cs.Id, null, $"{cs.Id} is at version {cs.Version} but has {transitions} audit entries."));
        else if (walk.Broken.Count == 0) problems.AddRange(walk.Compare(cs)); // an intact, complete chain: is this the suggestion it describes?
        return new(problems.Count == 0, chain.Count, walk.FirstBroken, problems, states);
    }

    /// <summary>
    /// One suggestion with everything the store can add (ADR 0029 §9): its chain and its content (<see cref="Verify"/>), the
    /// chain's head when the store keeps heads (the last entries removed, even ones that move no version), and the copies the
    /// store keeps of its fields (its columns, the record index).
    /// </summary>
    public static async Task<AuditVerifyResult> VerifyAsync(IChangeSetStore store, ChangeSet cs, CancellationToken ct)
    {
        var chain = await store.GetAuditAsync(cs.Id, ct);
        var result = Verify(cs, chain);
        var problems = result.Problems.ToList();
        if (store is IAuditChainHeads heads && await heads.GetChainHeadAsync(cs.Id, ct) is { } head && Short(chain, head) && problems.All(p => p.Code != AuditProblem.EntriesMissing))
            problems.Add(Missing(head, chain.Count));
        if (store is IStoredCopies copies) problems.AddRange((await copies.CheckCopiesAsync([cs.Id], ct)).Select(Copy));
        return result with { Intact = problems.Count == 0, Problems = problems };
    }

    private static bool Short(IReadOnlyList<AuditEntry> chain, AuditChainHead head) => chain.Count < head.Entries || (chain.Count == 0 ? 0 : chain.Max(e => e.Seq)) < head.LastSeq;

    private static AuditProblem Missing(AuditChainHead head, long found) =>
        new(AuditProblem.EntriesMissing, head.ChainId, null, $"The log of {head.ChainId} has {found} entries, but {head.Entries} were written up to entry {head.LastSeq}: the last ones are missing.");

    private static AuditProblem Copy(StoredCopyProblem p) =>
        new(AuditProblem.SuggestionChanged, p.ChangeSetId, null, $"The store's copy of {p.Copy} for {p.ChangeSetId} is not what the stored suggestion says.") { Element = AuditElement.StoredCopy };

    /// <summary>
    /// The seqs up to <paramref name="head"/> that are still missing after waiting up to <paramref name="wait"/>: a transaction
    /// that took its seq and still commits fills its gap; one still open after the wait is taken as rolled back (ADR 0016 §4).
    /// </summary>
    public static async Task<IReadOnlyList<long>> SettleAsync(IChangeSetStore store, long head, TimeSpan wait, CancellationToken ct)
    {
        // One full pass finds the gaps; after that only the gap numbers are asked again (review: a permanent gap - a rollback,
        // SQL Server's identity jump of 1000 - must not cost a full pass of the log every 100 ms).
        var gaps = new List<long>();
        long expected = 1, after = 0;
        while (true)
        {
            var page = await store.GetAuditPageAsync(new AuditPageQuery(Page, after, UpToSeq: head), ct);
            foreach (var e in page)
            {
                for (; expected < e.Seq; expected++) gaps.Add(expected);
                expected = e.Seq + 1;
                after = e.Seq;
            }
            if (page.Count < Page) break;
        }
        for (; expected <= head; expected++) gaps.Add(expected);
        var until = DateTimeOffset.UtcNow + wait;
        while (gaps.Count > 0 && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            var still = new List<long>();
            foreach (var (from, to) in Ranges(gaps))
            {
                var found = (await store.GetAuditPageAsync(new AuditPageQuery((int)Math.Min(to - from + 1, Page), from - 1, UpToSeq: to), ct))
                    .Select(e => e.Seq).ToHashSet();
                for (var s = from; s <= to; s++) if (!found.Contains(s)) still.Add(s);
            }
            gaps = still;
        }
        return gaps;
    }

    /// <summary>Consecutive numbers as ranges: one read per range of a gap, not one per number.</summary>
    private static IEnumerable<(long From, long To)> Ranges(List<long> numbers)
    {
        for (var i = 0; i < numbers.Count;)
        {
            var j = i;
            while (j + 1 < numbers.Count && numbers[j + 1] == numbers[j] + 1 && numbers[j + 1] - numbers[i] < Page - 1) j++;
            yield return (numbers[i], numbers[j]);
            i = j + 1;
        }
    }

    /// <summary>
    /// The whole log, or the snapshot up to <paramref name="upToSeq"/>: every chain intact, one entry per version of every
    /// ChangeSet, no entry without its ChangeSet. In a snapshot, a chain that goes on past its end is not missing entries.
    /// </summary>
    public static async Task<AuditVerifyResult> VerifyAllAsync(IChangeSetStore store, CancellationToken ct, long? upToSeq = null)
    {
        var walk = new Walk();
        long after = 0, count = 0;
        while (true)
        {
            var page = await store.GetAuditPageAsync(new AuditPageQuery(Page, after, UpToSeq: upToSeq), ct);
            foreach (var e in page) { walk.Add(e); after = e.Seq; count++; }
            if (page.Count < Page) break;
        }
        var problems = walk.Problems.ToList();
        var seen = new HashSet<Guid>();
        ChangeSetCursor? cursor = null;
        var all = Enum.GetValues<ChangeSetStatus>();
        while (true)
        {
            var changes = await store.ListPageAsync(new ChangeSetPageQuery(all, Page, cursor), ct);
            foreach (var cs in changes)
            {
                seen.Add(cs.Id);
                var length = walk.Length(cs.Id);
                if (walk.Broken.ContainsKey(cs.Id)) { }
                else if (length == cs.Version) problems.AddRange(walk.Compare(cs)); // no transition after the snapshot: the stored suggestion is this chain's
                else if (!await GoesOnAsync(store, cs.Id, upToSeq, ct))
                    problems.Add(new(AuditProblem.EntriesMissing, cs.Id, null, $"{cs.Id} is at version {cs.Version} but has {length} audit entries."));
                cursor = ChangeSetCursor.Of(cs);
            }
            if (store is IStoredCopies copies && changes.Count > 0) problems.AddRange((await copies.CheckCopiesAsync(changes.Select(c => c.Id).ToList(), ct)).Select(Copy));
            if (changes.Count < Page) break;
        }
        // A chain of a package's own entries (a lesson, a rule: ADR 0026 §5.8) has no versions and no change set; one with versions has lost its change.
        foreach (var orphan in walk.Chains.Where(id => !seen.Contains(id) && walk.Length(id) > 0))
            problems.Add(new(AuditProblem.EntryWithoutChange, orphan, null, $"The log has entries of {orphan}, but there is no such change."));
        if (store is IAuditChainHeads heads) await TailsAsync(store, heads, walk, upToSeq, problems, ct);
        return new(problems.Count == 0, count, walk.FirstBroken, problems, []);
    }

    /// <summary>
    /// Every chain against its head: a chain that ends before its head lost its last entries, or all of them. A chain that looks
    /// short is read once more before it is reported: an entry may have been written while the log was being walked.
    /// </summary>
    private static async Task TailsAsync(IChangeSetStore store, IAuditChainHeads heads, Walk walk, long? upToSeq, List<AuditProblem> problems, CancellationToken ct)
    {
        long after = 0;
        while (true)
        {
            var page = await heads.GetChainHeadsAsync(after, Page, ct);
            foreach (var head in page)
            {
                after = head.LastSeq;
                if (upToSeq is { } up && head.LastSeq > up) continue; // the chain goes on past the snapshot
                var (entries, last) = walk.Tail(head.ChainId);
                if (entries >= head.Entries && last >= head.LastSeq || walk.Broken.ContainsKey(head.ChainId)) continue;
                var now = await store.GetAuditAsync(head.ChainId, ct);
                if (await heads.GetChainHeadAsync(head.ChainId, ct) is { } again && Short(now, again) && !problems.Any(p => p.ChangeSetId == head.ChainId && p.Code == AuditProblem.EntriesMissing))
                    problems.Add(Missing(again, now.Count));
            }
            if (page.Count < Page) break;
        }
    }

    /// <summary>In a snapshot: the change has entries after its end (it moved on, or was made, after the snapshot).</summary>
    private static async Task<bool> GoesOnAsync(IChangeSetStore store, Guid id, long? upToSeq, CancellationToken ct) =>
        upToSeq is { } up && (await store.GetAuditPageAsync(new AuditPageQuery(1, up, ChangeSetId: id), ct)).Count > 0;

    /// <summary>The chains as the entries come, by Seq.</summary>
    private sealed class Walk
    {
        private readonly Dictionary<Guid, (string Hash, long Length, int Version, long Entries, long LastSeq)> _last = new();
        private readonly Dictionary<Guid, AuditFacts> _facts = new();
        public Dictionary<Guid, long> Broken { get; } = new();
        public List<AuditProblem> Problems { get; } = [];
        public long? FirstBroken => Broken.Count == 0 ? null : Broken.Values.Min();
        public IEnumerable<Guid> Chains => _last.Keys;
        public long Length(Guid id) => _last.TryGetValue(id, out var l) ? l.Length : 0;
        public (long Entries, long LastSeq) Tail(Guid id) => _last.TryGetValue(id, out var l) ? (l.Entries, l.LastSeq) : (0, 0);

        public void Add(AuditEntry e)
        {
            var (prev, length, version, entries, _) = _last.TryGetValue(e.ChangeSetId, out var l) ? l : (AuditChain.Genesis, 0L, 0, 0L, 0L);
            _last[e.ChangeSetId] = (e.Hash, length + (AuditEvents.MovesNoVersion(e.Event) ? 0 : 1), e.HashVersion, entries + 1, e.Seq); // the length counts versions
            if (Broken.ContainsKey(e.ChangeSetId)) return;
            if (AuditChain.Check(e, prev, version) is not { } code)
            {
                if (!AuditEvents.MovesNoVersion(e.Event) || _facts.ContainsKey(e.ChangeSetId)) Facts(e.ChangeSetId).Add(e);
                return;
            }
            Broken[e.ChangeSetId] = e.Seq;
            _facts.Remove(e.ChangeSetId);
            Problems.Add(new(code, e.ChangeSetId, e.Seq, code switch
            {
                AuditProblem.UnknownVersion => $"Audit entry {e.Seq} of {e.ChangeSetId} states hash version {e.HashVersion}, which this library does not know.",
                AuditProblem.VersionWentBack => $"Audit entry {e.Seq} of {e.ChangeSetId} states hash version {e.HashVersion} after an entry of version {version}: a chain's version never goes down.",
                _ => $"Audit entry {e.Seq} of {e.ChangeSetId} was changed after it was written.",
            }));
        }

        private AuditFacts Facts(Guid id) => _facts.TryGetValue(id, out var f) ? f : _facts[id] = new AuditFacts();

        /// <summary>The stored suggestion against what its intact chain says; its facts are let go once compared.</summary>
        public IReadOnlyList<AuditProblem> Compare(ChangeSet cs)
        {
            var problems = Facts(cs.Id).Compare(cs);
            _facts.Remove(cs.Id);
            return problems;
        }

        public string StateOf(AuditEntry e) =>
            !Broken.TryGetValue(e.ChangeSetId, out var at) || e.Seq < at ? AuditEntryState.Ok : e.Seq == at ? AuditEntryState.Broken : AuditEntryState.Unchecked;
    }
}
