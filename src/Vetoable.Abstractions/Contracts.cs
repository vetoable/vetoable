namespace Vetoable;

public interface IVetoableClock
{
    DateTimeOffset UtcNow { get; }
}

/// <summary>Runs the action through the host app's business logic inside a transaction and always rolls back (R6).</summary>
public interface IDryRunner
{
    Task<Diff> DryRunAsync(ActionCall action, Principal actingAs, CancellationToken ct);

    /// <summary>
    /// The change made from <paramref name="diff"/> is stored. A runner that sees its action reach outside after the dry run
    /// (ADR 0018 §5) calls <paramref name="fail"/> with why; the change, if it still waits, ends as failed.
    /// </summary>
    void Proposed(Diff diff, Guid changeSetId, Func<string, Task> fail) { }
}

/// <summary>Outcome of an apply attempt. Conflict: recordAppliedInSameTransaction returned false (another writer won); domain changes were rolled back.</summary>
public enum ApplyOutcome { Applied, FingerprintMismatch, Conflict }

/// <summary>
/// Runs the action again inside one transaction, replaying <paramref name="replay"/> (ADR 0002). If the new diff's fingerprint
/// equals <paramref name="expectedFingerprint"/>, it calls <paramref name="recordAppliedInSameTransaction"/> with the actual diff
/// (real keys) and commits; otherwise it rolls back (R3, R4). The callback returns false when the ChangeSet version changed
/// (another writer won, R5); then the applier must roll back the domain changes too.
/// </summary>
public interface IApplier
{
    Task<ApplyOutcome> ApplyAsync(
        ActionCall action,
        Principal actingAs,
        string expectedFingerprint,
        IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers,
        Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction,
        CancellationToken ct);

    /// <summary>The same, and when the fingerprint differs, <paramref name="mismatch"/> gets the diff the apply run made (ADR 0021 §4).</summary>
    Task<ApplyOutcome> ApplyAsync(ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct,
        Action<Diff> mismatch) =>
        ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, recordAppliedInSameTransaction, ct);

    /// <summary>
    /// The same, for the change set <paramref name="changeSetId"/>: the action may read its id and <paramref name="approvedBy"/>, the ids of the people
    /// whose approvals were counted (not everyone who may be asked about rights, such as the person who presses Apply), through the execution context
    /// (ADR 0026 point 20). A runner that does not know them ignores them.
    /// </summary>
    Task<ApplyOutcome> ApplyAsync(Guid changeSetId, IReadOnlyList<string> approvedBy, ActionCall action, Principal actingAs, string expectedFingerprint, IReadOnlyList<string> replay,
        IReadOnlyList<Principal> approvers, Func<Diff, CancellationToken, Task<bool>> recordAppliedInSameTransaction, CancellationToken ct,
        Action<Diff> mismatch) =>
        ApplyAsync(action, actingAs, expectedFingerprint, replay, approvers, recordAppliedInSameTransaction, ct, mismatch);
}

/// <summary>
/// Row scope (ADR 0006): may this approver see every row the ChangeSet changes, as it is in the database now? Rows created by
/// the change are checked again at apply, inside its transaction.
/// </summary>
public interface IRowScopeCheck
{
    Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet changeSet, CancellationToken ct);

    /// <summary>May this person see this row as it is now (ADR 0016 §2)? Under a row scope, a row that does not exist is outside it.</summary>
    Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct) => Task.FromResult(true);

    /// <summary>
    /// May this person read this row of a change's diff (a card, a list, an agent's view of its own change)? The default asks
    /// <see cref="CanSeeRowAsync"/> for the row the change names, so a host's own check fails closed with it. A row the change
    /// has not created yet has a proposed key ("+1"): the EF check tests the scope against the proposed values (ADR 0006).
    /// </summary>
    Task<bool> CanSeeChangeAsync(Principal person, EntityChange change, CancellationToken ct) =>
        CanSeeRowAsync(person, new RecordRef(change.Entity, change.Key), ct);
}

/// <summary>
/// Time and new ids for business actions. In dry-run the values are recorded; at apply the same values come back in the same
/// order, so a correct change is not Stale (ADR 0002). Outside Vetoable it returns real values: the same code serves the UI.
/// </summary>
public interface IVetoableValues
{
    /// <summary>The time the change is stamped with: recorded at dry-run, replayed at apply (the approved value is written).</summary>
    DateTimeOffset UtcNow();

    /// <summary>Real time, always. For rules that must hold when the change happens (deadlines, expiry): checked again at apply (ADR 0003).</summary>
    DateTimeOffset UtcNowForRules();

    Guid NewGuid();

}

/// <summary>Host authorization: who may propose an action and who may approve it (R8).</summary>
/// <summary>The built-in revert action: proposed only through ChangeSetService.ProposeRevertAsync (ADR 0009 §1).</summary>
public static class RevertAction
{
    public const string Name = "vetoable.revert";
}

/// <summary>What a revert of an applied ChangeSet runs (ADR 0009 §2): the action's compensation, or the inverse of its diff.</summary>
public interface IRevertPlanner
{
    /// <summary>The call to propose, or a VetoableException that says why this change cannot be taken back.</summary>
    ActionCall Plan(ChangeSet original);

    /// <summary>
    /// Why <see cref="Plan"/> would refuse, asked before anyone clicks (ADR 0016 §18): a code (<see cref="TakeBackCodes"/>),
    /// or null when it can be taken back.
    /// </summary>
    string? CannotTakeBack(ChangeSet original) => null;
}

/// <summary>Why a change cannot be taken back, as people read it (ADR 0016 §18).</summary>
public static class TakeBackCodes
{
    /// <summary>It sent messages (an email) and the action declares no undo: a database revert cannot call them back.</summary>
    public const string MessagesSent = "messages-sent";
    /// <summary>The app has no way to take changes back (no revert planner).</summary>
    public const string NotSetUp = "not-set-up";
    /// <summary>It changed a row of a table that has no class of its own (a link between two records): the built-in take-back does not write those.</summary>
    public const string LinkTable = "link-table";
    /// <summary>It deleted a record whose key the database makes: the record cannot be put back under that key.</summary>
    public const string DatabaseKey = "database-key";
    /// <summary>It deleted a record that has parts kept in tables of their own: they are not put back.</summary>
    public const string OwnedParts = "owned-parts";
    /// <summary>It changed something the app no longer has, or a part recorded on its own: by hand.</summary>
    public const string ByHand = "by-hand";

    /// <summary>The sentence for people; <paramref name="kinds"/> are the effects' kinds ("email").</summary>
    public static string Text(string code, IEnumerable<string> kinds) => code switch
    {
        MessagesSent when kinds.Contains("email") => "The customer was already emailed; this can't be taken back automatically.",
        MessagesSent => $"It already sent messages ({string.Join(", ", kinds.Distinct())}); this can't be taken back automatically.",
        LinkTable => "It changed a link between two records; this can't be taken back automatically.",
        DatabaseKey => "It deleted a record whose number the database gives out; this can't be taken back automatically.",
        OwnedParts => "It deleted a record together with parts of it kept elsewhere; this can't be taken back automatically.",
        ByHand => "It changed something that can't be taken back automatically.",
        _ => "Taking changes back is not set up in this app.",
    };
}

public interface IVetoableAuthorizer
{
    Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct);
    Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct);

    /// <summary>May the principal see this entity at all? Default: yes. Used to hide entities from describe/query/get.</summary>
    Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct) => Task.FromResult(true);

    /// <summary>May the principal use this action in general (before arguments are known)? Default: yes. Used to hide tools.</summary>
    Task<bool> CanUseActionAsync(Principal principal, string actionName, CancellationToken ct) => Task.FromResult(true);

    /// <summary>
    /// May this person read the whole audit log (ADR 0016 §3)? Default: no - closed until the host says who. The built-in
    /// authorizers read the ids in <c>Vetoable:Auditors</c>; only a person acting alone, never an agent.
    /// </summary>
    Task<bool> CanReadAuditAsync(Principal person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// May this person see every run of the built-in agent (ADR 0016 §6)? Default: no - a person sees the runs that acted for
    /// them. The built-in authorizers read the ids in <c>Vetoable:AgentOperators</c>; only a person acting alone.
    /// </summary>
    Task<bool> CanViewAgentRunsAsync(Principal person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// May this person see how the assistant is doing: the review record of every agent's suggestions (ADR 0024 §1)? Default:
    /// no. The built-in authorizers read the ids in <c>Vetoable:ReviewRecordViewers</c>; only a person acting alone. The
    /// reasons of rejections inside it still follow the change-by-change visibility.
    /// </summary>
    Task<bool> CanViewReviewRecordAsync(Principal person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// May this person administer Vetoable: see every agent's profile and what an agent sees acting for anyone (ADR 0016 §7)?
    /// Default: no. The built-in authorizers read the ids in <c>Vetoable:Admins</c>; only a person acting alone.
    /// </summary>
    Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// May this person see every setting in force: who approves, who sees what, the agents' limits, the guards (ADR 0030)? Default:
    /// no. The built-in authorizers read the ids in <c>Vetoable:SettingsViewers</c> (the ASP.NET Core one the policy
    /// <c>vetoable:settings</c> first) and let anyone who may administer see them too; only a person acting alone. It shows; it changes nothing.
    /// </summary>
    Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// May this person read the value of a sensitive field where an effect names it (<c>outbox.Field</c>, ADR 0016 §12)?
    /// Default: no - *** for everyone. The built-in authorizers read the ids in <c>Vetoable:SensitiveReaders</c> or the
    /// policy <c>vetoable:sensitive</c> (resource <c>"Entity.Field"</c>); only a person acting alone.
    /// </summary>
    Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// Has this person a named right a package declared (ADR 0026 §5.9), for example <c>lessons.manage</c> on an action (<paramref name="resource"/>)? Default: no, so a host's own
    /// authorizer needs no change. The built-in authorizers read the ids in <c>Vetoable:Rights:&lt;name&gt;</c> (the ASP.NET Core one the
    /// policy <c>vetoable:&lt;name&gt;</c>, with the resource, first); only a person acting alone. It never changes a right of the core.
    /// </summary>
    Task<bool> CanAsync(Principal person, string right, string? resource, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>
/// The values of one row as they are in the database now, formatted as diffs show them (ADR 0016 §5): what a card compares
/// with a pending change's "before". Null when there is no such row.
/// </summary>
public interface ICurrentValues
{
    Task<IReadOnlyDictionary<string, string?>?> ReadAsync(RecordRef record, CancellationToken ct);
}

/// <summary>
/// People's names for what people read ("Asked by Sam", ADR 0016 §11). Optional: without it the user directory's or the
/// signed-in user's name claim is used, else the id. Null: not known here.
/// </summary>
public interface IVetoablePeople
{
    Task<string?> NameAsync(Principal person, CancellationToken ct);
}

/// <summary>
/// The values of sensitive fields a change's free text could carry (ADR 0016 §11): of the rows it touches and of the records
/// they refer to, two steps away. People's texts (effects, summary) show them as ***, as the agent's view does.
/// </summary>
public interface ISensitiveValues
{
    Task<IReadOnlyCollection<string>> OfAsync(ChangeSet changeSet, CancellationToken ct);
}

/// <summary>What the code says about an action. The only source of truth for its category and approvals (never the caller).</summary>
/// <param name="PackageId">The package the action belongs to (ADR 0026 point 6); null for the app's own. Such an action is never an agent's tool and is refused for an agent author.</param>
/// <param name="Right">The named right that decides who proposes and approves it; set when <paramref name="PackageId"/> is.</param>
public sealed record ActionDefinition(string Name, string SignatureHash, ActionCategory Category, int? RequiredApprovals = null, string? PackageId = null, string? Right = null);

/// <summary>An action as a package's page lists it (ADR 0026 point 22): read-only, in-process, never a tool.</summary>
public sealed record ActionListing(string Name, string? Label, string? Description, ActionCategory Category, bool IsPackageAction, string? PackageId);

/// <summary>Actions as declared in code at startup (R9).</summary>
public interface IActionCatalog
{
    ActionDefinition? Find(string actionName);

    /// <summary>Every registered action, the package actions too (ADR 0026 point 22). The default is empty, so an older catalog still compiles.</summary>
    IReadOnlyList<ActionListing> List() => [];

    /// <summary>
    /// What the action's named right is about for this call (ADR 0026 point 19): the argument its <c>[ActionRight]</c> names, else the action's name.
    /// Null when the action names an argument and the call does not carry a usable one: the right is then never asked, the call is refused.
    /// </summary>
    string? ResourceOf(ActionCall call) => call.ActionName;

    string? CurrentSignatureHash(string actionName) => Find(actionName)?.SignatureHash;
}

public sealed record ApprovalRequirement(int RequiredApprovals, TimeSpan TimeToLive);

public interface IApprovalPolicy
{
    ApprovalRequirement For(ActionCall action, Diff diff);
}

/// <summary>Single storage for ChangeSets and their audit. Every update is compare-and-swap on Version (R5).</summary>
/// <summary>
/// A store that honours <see cref="ChangeSetPageQuery.InstructionSource"/> and <see cref="ChangeSetPageQuery.InstructionId"/> in <c>ListPageAsync</c>
/// (the built-in stores do, from an index). Any other store is paged and filtered in memory by <see cref="ChangeSetPages"/>: slow, not wrong.
/// </summary>
public interface IInstructionIndex;

/// <summary>Paging that is right for every store, whatever filters the query holds (ADR 0026 point 31).</summary>
public static class ChangeSetPages
{
    /// <summary>
    /// <see cref="IChangeSetStore.ListPageAsync"/>, and for a query that filters by instruction on a store that does not index them (not an
    /// <see cref="IInstructionIndex"/>): the pages of the query without the filter, read until <see cref="ChangeSetPageQuery.Limit"/> suggestions
    /// remain or the store is empty, and filtered here.
    /// </summary>
    public static async Task<IReadOnlyList<ChangeSet>> ListPageAsync(IChangeSetStore store, ChangeSetPageQuery query, CancellationToken ct)
    {
        if (!query.ByInstruction || store is IInstructionIndex) return await store.ListPageAsync(query, ct);
        if (query.InstructionSource is null || query.InstructionId is null) throw new ArgumentException("An instruction filter needs both its source and its id.");
        var kept = new List<ChangeSet>();
        var plain = query with { InstructionSource = null, InstructionId = null, Limit = Math.Max(query.Limit, 100) };
        var after = query.After;
        while (kept.Count < query.Limit)
        {
            var page = await store.ListPageAsync(plain with { After = after }, ct);
            foreach (var cs in page) { if (query.KeepsByInstruction(cs)) kept.Add(cs); after = ChangeSetCursor.Of(cs); if (kept.Count == query.Limit) break; }
            if (page.Count < plain.Limit) break;
        }
        return kept;
    }
}

public interface IChangeSetStore
{
    /// <summary>
    /// Which log this store reads (ADR 0017 §8): two stores with one SourceId read the same audit log. Entity Framework names
    /// its provider, database and schema; by default, a store is its own source (this instance). A store made per request must
    /// implement SourceId (the same value for the same audit log) to share a Partition key of the events stream.
    /// </summary>
    string SourceId => StoreSource.Of(this);

    Task InsertAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct);

    /// <summary>
    /// Writes <paramref name="next"/> only if the stored version equals <paramref name="expectedVersion"/>; the audit (R7) and the
    /// events (ADR 0005) are written in the same write, or nothing is.
    /// </summary>
    Task<bool> TryUpdateAsync(ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct);

    /// <summary>
    /// Inserts <paramref name="changeSet"/> and, in the same write, moves <paramref name="other"/> from
    /// <paramref name="otherExpectedVersion"/> by compare-and-swap, each with its audit and events. False, and nothing written,
    /// when the stored version of the other is not the expected one (a revert marks its original: ADR 0015 §5).
    /// </summary>
    Task<bool> TryInsertWithAsync(ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events,
        ChangeSet other, long otherExpectedVersion, AuditDraft otherAudit, IReadOnlyList<ChangeSetEvent> otherEvents, CancellationToken ct);

    Task<ChangeSet?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>ChangeSets in these states, newest first (lists for people; sprint 3 retro S3-6).</summary>
    Task<IReadOnlyList<ChangeSet>> ListAsync(IReadOnlyCollection<ChangeSetStatus> statuses, int limit, CancellationToken ct);

    /// <summary>
    /// One page by keyset (ADR 0015 §6): newest first - CreatedAt descending, then Id ascending in the store's own order - after
    /// <see cref="ChangeSetPageQuery.After"/>, at most <see cref="ChangeSetPageQuery.Limit"/>. Pages never repeat a ChangeSet, and a
    /// read from the first page holds every one committed before it. One committed late with a CreatedAt behind a reader's cursor
    /// (clock skew between instances, a slow commit) is only on a fresh read (ADR 0015, written limits).
    /// </summary>
    Task<IReadOnlyList<ChangeSet>> ListPageAsync(ChangeSetPageQuery query, CancellationToken ct);

    /// <summary>
    /// How many suggestions of agents, created in the window, are in each status, per agent and action (ADR 0024 step 1): one
    /// grouped read. The default reads pages of <see cref="ListPageAsync"/>; the built-in stores count in the database.
    /// </summary>
    Task<IReadOnlyList<SuggestionCount>> CountSuggestionsAsync(SuggestionCountQuery query, CancellationToken ct) => SuggestionCounts.FromPagesAsync(this, query, ct);

    /// <summary>What the sweeper must move now: Pending/Approved past TTL, Approved with a requested apply that is due (D2).</summary>
    Task<IReadOnlyList<ChangeSet>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct);

    Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct);

    /// <summary>The audit entries of one ChangeSet, by Seq: its whole chain (ADR 0016 §2).</summary>
    Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct);

    /// <summary>A page of the audit log by Seq, oldest first, after <see cref="AuditPageQuery.AfterSeq"/> (ADR 0016 §4).</summary>
    Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery query, CancellationToken ct);

    /// <summary>
    /// The highest committed Seq; 0 for an empty log. The same method as the events stream's (ADR 0017): it ends
    /// an export's snapshot here (ADR 0016 §4).
    /// </summary>
    Task<long> GetAuditHeadAsync(CancellationToken ct);

    /// <summary>
    /// The events of one ChangeSet after <paramref name="afterVersion"/>, by version: the ones written with its transitions
    /// (ADR 0005 §1, ADR 0008 §1), so a reader sees exactly the transitions that committed.
    /// </summary>
    Task<IReadOnlyList<ChangeSetEvent>> GetEventsAsync(Guid changeSetId, long afterVersion, CancellationToken ct);

    /// <summary>
    /// The committed audit entries after <paramref name="afterSeq"/> in Seq order, at most <paramref name="limit"/>, each with the
    /// version its transition made (the live stream of ADR 0017). A number a transaction holds is missing until it commits.
    /// Required, with no default over <see cref="GetAuditAsync(CancellationToken)"/>: read by the key from <paramref name="afterSeq"/>, never the
    /// whole log (review E3-2).
    /// </summary>
    Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct);
}

/// <summary>
/// One transition in the audit log's order: its Seq, the ChangeSet, the event and the version it made. The n-th audit entry of a
/// ChangeSet made version n: every transition writes exactly one entry (R7).
/// </summary>
public sealed record AuditPosition(long Seq, Guid ChangeSetId, string Event, long Version, DateTimeOffset AtUtc)
{
    /// <summary>From the whole log: for stores that hold it in memory anyway.</summary>
    public static async Task<IReadOnlyList<AuditPosition>> FromLogAsync(Task<IReadOnlyList<AuditEntry>> log, long afterSeq, int limit)
    {
        var versions = new Dictionary<Guid, long>();
        var result = new List<AuditPosition>();
        foreach (var a in (await log).OrderBy(a => a.Seq))
        {
            // A question (ADR 0023) is in the chain but moves no version: the version stays the change set's own.
            var version = versions[a.ChangeSetId] = versions.GetValueOrDefault(a.ChangeSetId) + (AuditEvents.MovesNoVersion(a.Event) ? 0 : 1);
            if (a.Seq > afterSeq && result.Count < limit) result.Add(new AuditPosition(a.Seq, a.ChangeSetId, a.Event, version, a.AtUtc));
        }
        return result;
    }
}

/// <summary>A source id per object, for stores that do not name theirs: the instance itself, never a recycled hash.</summary>
public static class StoreSource
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> Ids = new();

    public const string PerInstance = "instance:";

    public static string Of(object store) => Ids.GetValue(store, _ => $"{PerInstance}{Guid.NewGuid():N}");

    /// <summary>The default: the store did not name its log, so every instance is a source of its own.</summary>
    public static bool IsPerInstance(string sourceId) => sourceId.StartsWith(PerInstance, StringComparison.Ordinal);
}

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
/// A custom <see cref="IChangeSetStore"/> should honour FromUtc, ToUtc, AnyRecord, ActionName, AgentId and AgentsOnly; the review record checks them again, so a
/// store that ignores them is slow, not wrong. <see cref="InstructionSource"/> and <see cref="InstructionId"/> are different: a custom store that does not
/// implement <see cref="IInstructionIndex"/> ignores them and answers wrongly, so they are honoured only through <see cref="ChangeSetPages.ListPageAsync"/>, which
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

/// <summary>One record of the app: the entity as diffs name it and the key as diffs show it ("Order", "10249").</summary>
public sealed record RecordRef(string Entity, string Key)
{
    /// <summary>Longer keys are not indexed (ADR 0016, written limits).</summary>
    public const int MaxKeyLength = 512, MaxEntityLength = 128;

    /// <summary>
    /// The records a ChangeSet touches: rows of its diff that exist (a new row's "+n" is not a record yet) and every row of the
    /// diff of its apply, with real keys. What the store indexes with every write of the ChangeSet.
    /// </summary>
    public static IReadOnlyList<RecordRef> Of(ChangeSet cs) =>
        cs.Diff.Changes.Where(c => !IsNotARecordYet(c)).Concat(cs.AppliedDiff?.Changes ?? [])
            .Select(c => new RecordRef(c.Entity, c.Key))
            .Where(r => r.Key.Length <= MaxKeyLength && r.Entity.Length <= MaxEntityLength)
            .Distinct().ToList();

    /// <summary>
    /// A row the change creates, under the "+n" the diff gives it until the database makes its key: what the diff's builder marked
    /// (<see cref="EntityChange.PlaceholderKey"/>). Only for a diff stored before the mark existed is it read off the key, and then only a
    /// created row can be one: a changed or deleted row is named by its real key, whatever that starts with (a phone number "+1 555…").
    /// </summary>
    public static bool IsNotARecordYet(EntityChange change) => change.PlaceholderKey ?? (change.Kind == ChangeKind.Added && change.Key.StartsWith('+'));

    /// <summary>
    /// The same question for a row named by entity and key (an effect's reference, a difference found at apply): the row of the diff
    /// with that name answers. A name the diff has no row for is an existing record, whatever its key starts with.
    /// </summary>
    public static bool IsNotARecordYet(Diff diff, string entity, string key) =>
        diff.Changes.FirstOrDefault(c => c.Entity == entity && c.Key == key) is { } change && IsNotARecordYet(change);

    /// <summary>The rows of a ChangeSet that <see cref="Of"/> leaves out because their entity or key is too long to index.</summary>
    public static IEnumerable<EntityChange> TooLong(ChangeSet cs) =>
        cs.Diff.Changes.Concat(cs.AppliedDiff?.Changes ?? []).Where(c => c.Key.Length > MaxKeyLength || c.Entity.Length > MaxEntityLength);

    /// <summary>"Order:10249" (the first colon splits: entity names have none); null when it is not that shape.</summary>
    public static RecordRef? Parse(string text)
    {
        var colon = text.IndexOf(':');
        return colon > 0 && colon < text.Length - 1 ? new RecordRef(text[..colon], text[(colon + 1)..]) : null;
    }

    public override string ToString() => $"{Entity}:{Key}";
}

/// <summary>
/// Filters of the audit log (ADR 0016 §4). <see cref="ActorId"/> is a person: their own entries and the ones an agent wrote for
/// them ("sam" and "sam via agent:x"). <see cref="FromUtc"/> is inclusive, <see cref="ToUtc"/> exclusive; <see cref="UpToSeq"/>
/// ends a snapshot (inclusive).
/// </summary>
public sealed record AuditPageQuery(int Limit, long AfterSeq = 0, Guid? ChangeSetId = null, RecordRef? Record = null, string? ActorId = null,
    DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null, long? UpToSeq = null)
{
    /// <summary>The same filters in memory, for stores without a query language.</summary>
    public bool Matches(AuditEntry e) =>
        e.Seq > AfterSeq && (UpToSeq is not { } up || e.Seq <= up) && (ChangeSetId is not { } id || e.ChangeSetId == id)
        && (ActorId is null || e.ActorId == ActorId || e.ActorId.StartsWith(ActorId + " via ", StringComparison.Ordinal))
        && (FromUtc is not { } from || e.AtUtc >= from) && (ToUtc is not { } to || e.AtUtc < to);
}

/// <summary>Audit content before the store assigns Seq and the hash chain.</summary>
/// <remarks>
/// <see cref="AtUtc"/> is rounded down to whole microseconds here, the one place every writer passes through: the entry is hashed
/// from this value and read back from the database, and PostgreSQL keeps microseconds while a Linux clock has 100 ns. A caller
/// cannot forget the rounding, and the chain verifies on every provider.
/// </remarks>
public sealed record AuditDraft(Guid ChangeSetId, string Event, string ActorId, DateTimeOffset AtUtc, string PayloadJson)
{
    // Both paths round: the initializer (it writes the field directly, past the accessor) and the accessor, so
    // `with { AtUtc = ... }` cannot skip it either.
    public DateTimeOffset AtUtc { get; init => field = Micro(value); } = Micro(AtUtc);

    static DateTimeOffset Micro(DateTimeOffset t) => new(t.Ticks - t.Ticks % 10, t.Offset);
}

/// <summary>The window (FromUtc inclusive, ToUtc exclusive) and filters of <see cref="IChangeSetStore.CountSuggestionsAsync"/>.</summary>
public sealed record SuggestionCountQuery(DateTimeOffset FromUtc, DateTimeOffset ToUtc, string? AgentId = null, string? ActionName = null, bool IncludeTrial = false);

/// <summary>Suggestions an agent made (never a person's own change, never a take-back) of one action in one status.</summary>
public sealed record SuggestionCount(string AgentId, string ActionName, ChangeSetStatus Status, int Count);

/// <summary>The agent a suggestion was made through, as the store writes it to AgentId; null for a person's own change.</summary>
public static class SuggestionCounts
{
    public static string? AgentOf(ChangeSet cs) => cs.Author.ActingAgent?.Id;

    /// <summary>The count by paging: for a store with no better way, and the reference the built-in stores are tested against.</summary>
    public static async Task<IReadOnlyList<SuggestionCount>> FromPagesAsync(IChangeSetStore store, SuggestionCountQuery q, CancellationToken ct)
    {
        var seen = new HashSet<Guid>();
        var counts = new Dictionary<(string, string, ChangeSetStatus), int>();
        ChangeSetCursor? after = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await store.ListPageAsync(new ChangeSetPageQuery(Enum.GetValues<ChangeSetStatus>(), 200, after, FromUtc: q.FromUtc, ToUtc: q.ToUtc,
                ActionName: q.ActionName, AgentId: q.AgentId, AgentsOnly: true, ExcludeTrial: !q.IncludeTrial), ct);
            var fresh = 0;
            foreach (var cs in page)
            {
                if (cs.CreatedAtUtc < q.FromUtc || cs.CreatedAtUtc >= q.ToUtc || !seen.Add(cs.Id)) continue; // a store that ignored the window, or a page seen twice
                fresh++;
                if (AgentOf(cs) is not { } agent || cs.RevertOf is not null || cs.IsTrial && !q.IncludeTrial || cs.Action.ActionName == RevertAction.Name
                    || q.AgentId is not null && q.AgentId != agent || q.ActionName is not null && q.ActionName != cs.Action.ActionName) continue;
                var key = (agent, cs.Action.ActionName, cs.Status);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
            if (page.Count < 200 || fresh == 0) break; // a store that ignores the cursor would loop for ever
            after = ChangeSetCursor.Of(page[^1]);
        }
        return counts.Select(c => new SuggestionCount(c.Key.Item1, c.Key.Item2, c.Key.Item3, c.Value)).ToList();
    }
}
