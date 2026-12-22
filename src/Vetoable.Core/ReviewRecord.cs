namespace Vetoable;

/// <summary>The window and the filters of a review record: suggestions created in [FromUtc, ToUtc), of one agent and/or action. Trial suggestions are left out unless <c>IncludeTrial</c> (ADR 0026 §5.4).</summary>
internal sealed record ReviewRecordQuery(DateTimeOffset FromUtc, DateTimeOffset ToUtc, string? Agent = null, string? Action = null, bool IncludeTrial = false);

/// <summary>A rejection that has a reason, for the list of reasons; the caller decides who may see it (ADR 0024 rule 7).</summary>
internal sealed record ReviewRejection(Guid ChangeSetId, DateTimeOffset AtUtc, string Reason);

/// <summary>
/// What people decided about one agent's suggestions of one action (ADR 0024 §1). Every suggestion is in exactly one of
/// Applied, TakenBack, Rejected, Withdrawn, Expired (also stale), Failed or Waiting; Redone says how many of the Rejected ones
/// a person then did themselves.
/// </summary>
internal sealed record ReviewRow(string Agent, string Action)
{
    public int Applied { get; init; }
    public int TakenBack { get; init; }
    public int Rejected { get; init; }
    public int Withdrawn { get; init; }
    public int Expired { get; init; }
    public int Failed { get; init; }
    /// <summary>Pending, or approved and not applied yet: nobody has decided the outcome.</summary>
    public int Waiting { get; init; }
    public int Redone { get; init; }

    public int Suggested => Decided + Waiting;
    public int Decided => Applied + TakenBack + Rejected + Withdrawn + Expired + Failed;

    /// <summary>"Applied and not taken back" over decided; null when nothing is decided yet.</summary>
    public double? RightFirstTime => Decided == 0 ? null : (double)Applied / Decided;

    /// <summary>Rejections with a reason, newest first.</summary>
    public IReadOnlyList<ReviewRejection> Rejections { get; init; } = [];
}

/// <summary>
/// The review record (ADR 0024 §1): the store counts the suggestions by agent, action and status; only the rejected ones are read,
/// for their reasons and for the redo search. A suggestion is one change set, so it is counted once whatever its audit chain holds.
/// No counter, no cache.
/// </summary>
internal static class ReviewRecord
{
    /// <summary>Under this many decided suggestions a page shows the count, not a percentage (ADR 0024 §1).</summary>
    public const int MinDecided = 10;

    /// <summary>A person's own suggestion counts as a redo only if it was made within this long after the rejection.</summary>
    public static readonly TimeSpan RedoWindow = TimeSpan.FromDays(7);

    private const int Page = 200, RedoBatch = 40, RecordsPerRejection = 100;

    /// <summary>What the redo search needs of a rejection, and no more.</summary>
    private sealed record Rejected(Guid Id, DateTimeOffset At, HashSet<RecordRef> Records);

    /// <remarks>
    /// A custom store should honour the window, AnyRecord, ActionName and AgentId; one that ignores them is slow, not wrong:
    /// the rejected suggestions are checked again here.
    /// </remarks>
    public static async Task<IReadOnlyList<ReviewRow>> ReadAsync(IChangeSetStore store, ReviewRecordQuery q, CancellationToken ct)
    {
        var counts = await store.CountSuggestionsAsync(new SuggestionCountQuery(q.FromUtc, q.ToUtc, q.Agent, q.Action, q.IncludeTrial), ct);
        var rows = new List<ReviewRow>();
        foreach (var g in counts.GroupBy(c => (c.AgentId, c.ActionName)).OrderBy(g => g.Key.AgentId, StringComparer.Ordinal).ThenBy(g => g.Key.ActionName, StringComparer.Ordinal))
        {
            int N(params ChangeSetStatus[] of) => g.Where(c => of.Contains(c.Status)).Sum(c => c.Count);
            var no = await RejectedAsync(store, q, g.Key.AgentId, g.Key.ActionName, ct);
            rows.Add(new ReviewRow(g.Key.AgentId, g.Key.ActionName)
            {
                Applied = N(ChangeSetStatus.Applied), TakenBack = N(ChangeSetStatus.Reverted), Rejected = N(ChangeSetStatus.Rejected), Withdrawn = N(ChangeSetStatus.Withdrawn),
                Expired = N(ChangeSetStatus.Expired, ChangeSetStatus.Stale), Failed = N(ChangeSetStatus.Failed), Waiting = N(ChangeSetStatus.Pending, ChangeSetStatus.Approved),
                Redone = await RedoneAsync(store, g.Key.ActionName, no.Redo, q.IncludeTrial, ct), Rejections = no.Reasons.OrderByDescending(r => r.AtUtc).ThenBy(r => r.ChangeSetId).ToList(),
            });
        }
        return rows;
    }

    /// <summary>The rejected suggestions of one agent and action: the reasons they carry, and what the redo search needs.</summary>
    private static async Task<(List<ReviewRejection> Reasons, List<Rejected> Redo)> RejectedAsync(IChangeSetStore store, ReviewRecordQuery q, string agent, string action, CancellationToken ct)
    {
        (List<ReviewRejection> reasons, List<Rejected> redo, var seen) = ([], [], new HashSet<Guid>());
        await foreach (var cs in Pages(store, new ChangeSetPageQuery([ChangeSetStatus.Rejected], Page, FromUtc: q.FromUtc, ToUtc: q.ToUtc, ActionName: action, AgentId: agent, AgentsOnly: true, ExcludeTrial: !q.IncludeTrial), ct))
        {
            if (cs.CreatedAtUtc < q.FromUtc || cs.CreatedAtUtc >= q.ToUtc || cs.Status != ChangeSetStatus.Rejected || cs.Action.ActionName != action
                || cs.RevertOf is not null || cs.IsTrial && !q.IncludeTrial || SuggestionCounts.AgentOf(cs) != agent || !seen.Add(cs.Id)) continue;
            var no = cs.Approvals.LastOrDefault(a => a.Decision == Decision.Reject);
            var at = no?.AtUtc ?? cs.CreatedAtUtc;
            if (no?.Reason is { } reason && !string.IsNullOrWhiteSpace(reason)) reasons.Add(new ReviewRejection(cs.Id, at, reason));
            if (RecordRef.Of(cs).Take(RecordsPerRejection).ToHashSet() is { Count: > 0 } records) redo.Add(new Rejected(cs.Id, at, records));
        }
        return (reasons, redo);
    }

    /// <summary>
    /// Rejections a person redid: their own suggestion of the same action, applied, touching one of the same records, made from the
    /// rejection to 7 days after it. Found through the record index in batches, never by reading every applied change.
    /// </summary>
    private static async Task<int> RedoneAsync(IChangeSetStore store, string action, List<Rejected> rejected, bool includeTrial, CancellationToken ct)
    {
        var redone = new HashSet<Guid>();
        var ordered = rejected.OrderBy(r => r.At).ToList();
        for (var i = 0; i < ordered.Count; i += RedoBatch)
        {
            var batch = ordered.Skip(i).Take(RedoBatch).ToList();
            foreach (var chunk in batch.SelectMany(b => b.Records).Distinct().Chunk(ChangeSetPageQuery.MaxAnyRecord))
                await foreach (var person in Pages(store, new ChangeSetPageQuery([ChangeSetStatus.Applied], Page, FromUtc: batch[0].At,
                                   ToUtc: batch[^1].At + RedoWindow + TimeSpan.FromTicks(1), AnyRecord: chunk, ActionName: action, ExcludeTrial: !includeTrial), ct))
                {
                    if (person.Status != ChangeSetStatus.Applied || person.Action.ActionName != action || !IsPersonsOwn(person) || person.IsTrial && !includeTrial) continue;
                    var touched = RecordRef.Of(person);
                    foreach (var r in batch)
                        if (person.CreatedAtUtc >= r.At && person.CreatedAtUtc - r.At <= RedoWindow && r.Records.Overlaps(touched)) redone.Add(r.Id);
                }
        }
        return redone.Count;
    }

    /// <summary>Every page of a query, by keyset; a store that ignores the cursor would loop for ever, so a page with nothing new ends it.</summary>
    private static async IAsyncEnumerable<ChangeSet> Pages(IChangeSetStore store, ChangeSetPageQuery q, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var seen = new HashSet<Guid>();
        ChangeSetCursor? after = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await store.ListPageAsync(q with { After = after }, ct);
            var fresh = 0;
            foreach (var cs in page)
                if (seen.Add(cs.Id)) { fresh++; yield return cs; }
            if (page.Count < q.Limit || fresh == 0) yield break;
            after = ChangeSetCursor.Of(page[^1]);
        }
    }

    /// <summary>A change a person made on their own: not through an agent, not a take-back.</summary>
    private static bool IsPersonsOwn(ChangeSet cs) =>
        cs.Initiator == InitiatorKind.Human && cs.Author.ActingAgent is null && cs.RevertOf is null && cs.Author.Kind == PrincipalKind.Human;
}
