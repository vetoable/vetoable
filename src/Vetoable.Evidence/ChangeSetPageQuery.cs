namespace Vetoable;

/// <summary>Where the next page starts: after this ChangeSet in the newest-first order.</summary>
public sealed record ChangeSetCursor(DateTimeOffset CreatedAtUtc, Guid Id)
{
    /// <summary>The position is a suggestion the reader may not see: a client never gets it in the clear.</summary>
    public bool Hidden { get; init; }

    public static ChangeSetCursor Of(ChangeSet cs) => new(cs.CreatedAtUtc, cs.Id);
}

/// <summary>
/// A page of ChangeSets in these states; with <paramref name="AuthorSubject"/>, only the ones that subject asked for (an agent
/// acting for them included); with <paramref name="Record"/>, only the ones that touch this record (ADR 0016 §1); with
/// <paramref name="AnyRecord"/>, only the ones that touch at least one of these records; with <paramref name="FromUtc"/>
/// (inclusive) and <paramref name="ToUtc"/> (exclusive), only the ones created in that window (ADR 0024 §1, the review record).
/// <paramref name="ActionName"/> and <paramref name="AgentId"/> keep the ones of that action / made through that agent;
/// <paramref name="AgentsOnly"/> the ones an agent made (not a person's own change); <paramref name="ExcludeTrial"/> leaves out trial suggestions (ADR 0026 §5.4).
/// A custom <c>IChangeSetStore</c> should honour FromUtc, ToUtc, AnyRecord, ActionName, AgentId and AgentsOnly; the review record checks them again, so a
/// store that ignores them is slow, not wrong. <see cref="InstructionSource"/> and <see cref="InstructionId"/> are different: a custom store that does not
/// implement <c>IInstructionIndex</c> ignores them and answers wrongly, so they are honoured only through <c>ChangeSetPages.ListPageAsync</c>, which
/// pages and filters in memory for such a store. Instructions compare ignoring case (ASCII, as the index stores them).
/// </summary>
public sealed record ChangeSetPageQuery(IReadOnlyCollection<ChangeSetStatus> Statuses, int Limit, ChangeSetCursor? After = null,
    Principal? AuthorSubject = null, RecordRef? Record = null, DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null,
    IReadOnlyCollection<RecordRef>? AnyRecord = null, string? ActionName = null, string? AgentId = null, bool AgentsOnly = false, bool ExcludeTrial = false,
    string? InstructionSource = null, string? InstructionId = null)
{
    /// <summary>The longest source and id of an instruction the index holds (ADR 0026 point 31); a longer one is not indexed.</summary>
    public const int MaxInstructionSource = 64, MaxInstructionId = 256;

    /// <summary>
    /// Whether an instruction's source and id can be in the index, the one rule C#, the upgrade step's SQL and verify all use: 1 to 64 and 1 to 256 characters, each a
    /// letter or digit of ASCII or one of <c>. _ : -</c>. Plain ASCII, so a length and a case mean the same on every provider (no surrogate pairs, no collation).
    /// The agent drops a part that is not (<c>AgentInstructions</c>), so nothing unindexable reaches an Origin.
    /// </summary>
    public static bool IsIndexable(string source, string id) =>
        source.Length is >= 1 and <= MaxInstructionSource && id.Length is >= 1 and <= MaxInstructionId && IsToken(source) && IsToken(id);

    private static bool IsToken(string s) => s.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or ':' or '-');

    /// <summary>How the index keeps a source or an id and how the filter compares: lower case (ASCII), so SQL Server's case-insensitive collations and the others agree.</summary>
    public static string Canonical(string s) => s.ToLowerInvariant();

    /// <summary>Whether the query asks for suggestions by an instruction they used (both parts, or none).</summary>
    public bool ByInstruction => InstructionSource is not null || InstructionId is not null;

    /// <summary>The suggestions this query's instruction filter keeps: the ones whose immutable Origin names that source and id (any version).</summary>
    public bool KeepsByInstruction(ChangeSet cs) => !ByInstruction || (cs.Origin.Instructions ?? []).Any(i => string.Equals(i.Source, InstructionSource, StringComparison.OrdinalIgnoreCase) && string.Equals(i.Id, InstructionId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The most records <see cref="AnyRecord"/> may hold: a provider's parameter limit is lower than a diff can be long.</summary>
    public const int MaxAnyRecord = 500;
}
