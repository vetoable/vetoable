namespace Vetoable;

/// <summary>How many entries a chain has and where it ends, kept beside the log with every append (ADR 0029 §9).</summary>
public sealed record AuditChainHead(Guid ChainId, long Entries, long LastSeq);

/// <summary>
/// A store that keeps a head per chain: a verify then sees the last entries of a chain removed, and a chain removed whole, even
/// when they move no version of a suggestion (a question, a package's own entries). Optional: without it only versions are counted.
/// </summary>
public interface IAuditChainHeads
{
    Task<AuditChainHead?> GetChainHeadAsync(Guid chainId, CancellationToken ct);

    /// <summary>Heads ordered by <see cref="AuditChainHead.LastSeq"/>, after <paramref name="afterLastSeq"/>.</summary>
    Task<IReadOnlyList<AuditChainHead>> GetChainHeadsAsync(long afterLastSeq, int limit, CancellationToken ct);
}

/// <summary>
/// A store that lets one runner at a time apply a suggestion (ADR 0032). The claim is written before the action's method runs
/// and every instance of the app reads it; a runner that does not get it does not run the method. A claim ends with the
/// write that ends the attempt, with <see cref="ReleaseApplyAsync"/>, or when its time is up (the runner died). The built-in
/// stores implement it. With a store that does not, two applies of one suggestion can overlap as before: its rows are still
/// applied once, the method can run in both - and Vetoable says so at startup and on the settings page. A store that wraps
/// another one must pass this interface through, like every other optional interface of the store it wraps.
/// <para>
/// A claim never holds longer than <see cref="LongestHeld"/> from the reader's now, whatever is stored: a time further away
/// than that (a clock that jumped, a row edited by hand) is read as no claim.
/// </para>
/// </summary>
public interface IApplyClaims
{
    /// <summary>The longest a stored claim is believed, counted from the reader's now. <c>VetoableOptions.ApplyLease</c> is at most half of it.</summary>
    static TimeSpan LongestHeld => TimeSpan.FromHours(1);

    /// <summary>Whether a claim that ends at <paramref name="untilUtc"/> holds at <paramref name="nowUtc"/>: it has time left, and not more than <see cref="LongestHeld"/>.</summary>
    static bool Holds(DateTimeOffset untilUtc, DateTimeOffset nowUtc) => untilUtc > nowUtc && untilUtc <= nowUtc + LongestHeld;

    /// <summary>Until when a runner holds the apply of this suggestion, read at <paramref name="nowUtc"/>; null when nobody does.</summary>
    Task<DateTimeOffset?> GetApplyHeldUntilAsync(Guid id, DateTimeOffset nowUtc, CancellationToken ct);

    /// <summary>
    /// Takes the apply of an Approved suggestion for one runner until <paramref name="untilUtc"/>: one compare-and-swap. False,
    /// and nothing written, when its version is not <paramref name="version"/>, it is no longer Approved, or another runner
    /// holds a claim at <paramref name="nowUtc"/> (<see cref="Holds"/>). A store that is busy answers false or throws what its
    /// database threw; the caller reads both as "not now".
    /// </summary>
    Task<bool> TryClaimApplyAsync(Guid id, long version, DateTimeOffset nowUtc, DateTimeOffset untilUtc, CancellationToken ct);

    /// <summary>
    /// <see cref="IChangeSetStore.TryUpdateAsync"/>, and in the same write the claim: the request that makes a suggestion
    /// Approved and applies it at once holds the apply from the moment anyone can see it Approved.
    /// </summary>
    Task<bool> TryUpdateAndClaimApplyAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, DateTimeOffset untilUtc, CancellationToken ct);

    /// <summary>
    /// Gives back the claim taken until <paramref name="untilUtc"/>, if it is still the one stored: <paramref name="changeSet"/>
    /// (as the runner read it) is appliable again at once, or when its next attempt is due. Any other claim is left alone.
    /// </summary>
    Task ReleaseApplyAsync(ChangeSet changeSet, DateTimeOffset untilUtc, CancellationToken ct);
}

/// <summary>A copy of a suggestion's field that the store keeps for searching (a column, the record index) and that differs from the stored suggestion.</summary>
public sealed record StoredCopyProblem(Guid ChangeSetId, string Copy);

/// <summary>
/// A store that keeps copies of a suggestion's fields beside it (status, author, agent, action, the trial mark, the records it
/// touches): a verify compares them with the stored suggestion (ADR 0029 §9). Optional: a store with no copies has nothing to compare.
/// </summary>
public interface IStoredCopies
{
    Task<IReadOnlyList<StoredCopyProblem>> CheckCopiesAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct);
}
