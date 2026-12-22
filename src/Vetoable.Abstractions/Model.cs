using System.Text.Json.Serialization;

namespace Vetoable;

/// <summary>Who acts. Only humans may approve (R2).</summary>
/// <summary>
/// Human: a person of the company (staff). Customer: a person outside it (ADR 0016 §9) - approvals, the staff chat and MCP
/// refuse it by kind, and under row scope it sees only the rows a scope gives it.
/// </summary>
public enum PrincipalKind { Human, Agent, Service, Customer }

/// <summary>An identity from the host application's authentication (SSO), never a shared "admin".</summary>
/// <remarks>
/// Delegation: <c>Principal.Human("jordan").Via(Principal.Agent("agent:refunds"))</c> - the subject is Jordan (whose rights count
/// and who is the author), the actor is the agent (whose profile limits what it may do on her behalf).
/// </remarks>
public sealed record Principal(string Id, string DisplayName, PrincipalKind Kind)
{
    /// <summary>The agent acting on behalf of this subject, or null when the subject acts directly.</summary>
    public Principal? Actor { get; init; }

    public static Principal Human(string id, string? name = null) => new(id, name ?? id, PrincipalKind.Human);
    public static Principal Agent(string id, string? name = null) => new(id, name ?? id, PrincipalKind.Agent);
    public static Principal Customer(string id, string? name = null) => new(id, name ?? id, PrincipalKind.Customer);

    public Principal Via(Principal agent)
    {
        if (agent.Kind != PrincipalKind.Agent) throw new ArgumentException("Only an agent can act on behalf of someone.", nameof(agent));
        if (Kind == PrincipalKind.Agent) throw new ArgumentException("An agent cannot be the subject of a delegation.");
        return this with { Actor = agent with { Actor = null } };
    }

    /// <summary>The subject without the agent: what the host's own authorization is asked about.</summary>
    [JsonIgnore]
    public Principal Subject => Actor is null ? this : this with { Actor = null };

    /// <summary>The agent in this principal: the actor of a delegation, or the principal itself when an agent acts alone.</summary>
    [JsonIgnore]
    public Principal? ActingAgent => Actor ?? (Kind == PrincipalKind.Agent ? this : null);

    /// <summary>"jordan via agent:refunds" in the audit log.</summary>
    [JsonIgnore]
    public string AuditId => Actor is null ? Id : $"{Id} via {Actor.Id}";
}

/// <summary>What started the proposal.</summary>
public enum InitiatorKind { Human, Agent, Event }

public enum ChangeSetStatus { Pending, Approved, Applied, Rejected, Withdrawn, Expired, Stale, Failed, Reverted }

public enum Decision { Approve, Reject }

/// <summary>Category drives mandatory policy (e.g. decisions about people always need a human, no earned autonomy).</summary>
public enum ActionCategory { Ordinary, Money, DecisionAboutPerson }

/// <summary>A call of a business action: its name, the hash of its signature (R9) and canonical JSON arguments.</summary>
public sealed record ActionCall(string ActionName, string SignatureHash, string ArgumentsJson, ActionCategory Category = ActionCategory.Ordinary);

public enum ChangeKind { Added, Modified, Deleted }

public sealed record FieldChange(string Field, string? Before, string? After)
{
    /// <summary>Set when After is a reference ("+n") to a row created by the same change: the referenced entity (ADR 0003).</summary>
    public string? Ref { get; init; }
}

public sealed record EntityChange(string Entity, string Key, ChangeKind Kind, IReadOnlyList<FieldChange> Fields)
{
    /// <summary>The record's name for people when the change was made ("Adventurer GPS Watch", ADR 0019 §7). Not fingerprinted.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// Whether <see cref="Key"/> is the "+n" the diff gives a row the change creates until the database makes its key. Said by whoever
    /// builds the diff, never read off the key: a real key may start with "+" (a phone number). Null in a diff stored before the mark
    /// existed. Not fingerprinted.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? PlaceholderKey { get; init; }
}

/// <summary>A side effect that will happen only after Apply (e.g. an email), shown to approvers. The payload is fingerprinted.</summary>
public sealed record PlannedEffect(string Kind, string Description, string PayloadJson = "{}");

/// <summary>What a dry-run produced: the data changes and the effects that will be dispatched after commit.</summary>
public sealed record Diff(IReadOnlyList<EntityChange> Changes, IReadOnlyList<PlannedEffect> Effects)
{
    /// <summary>Values handed out by IVetoableValues in dry-run, replayed in the same order at apply (ADR 0002). Not fingerprinted.</summary>
    public IReadOnlyList<string> Replay { get; init; } = [];

    /// <summary>
    /// The stamped declarations of the entities this diff changes, "Entity.Field:kind" in canonical order (ADR 0028 §8). Part of the
    /// fingerprint, so a suggestion approved under one declaration of an entity is out of date under another; an entity that declares
    /// nothing contributes nothing, so a diff of undeclared entities fingerprints exactly as it did before declarations existed.
    /// </summary>
    public IReadOnlyList<string> Declared { get; init; } = [];

    [JsonIgnore] // computed: never part of the stored suggestion
    public bool IsEmpty => Changes.Count == 0 && Effects.Count == 0;
    public static Diff Empty { get; } = new([], []);
}

/// <summary>A person's decision on a suggestion, with what it was a decision on (ADR 0029 §6).</summary>
public sealed record Approval(string ApproverId, Decision Decision, DateTimeOffset AtUtc, string? Reason)
{
    /// <summary>
    /// The suggestion's fingerprint when the person decided, with its version: evidence of what was approved, also in the decision's
    /// audit entry. Null only on a decision written before fingerprints had versions; such an approval counts only for a version 1 fingerprint.
    /// </summary>
    public string? Fingerprint { get; init; }

    /// <summary>The author decided on their own suggestion through <c>AllowSelfApprovalInDevelopment</c> (Development only): marked here and in the audit entry.</summary>
    public bool SelfApprovalInDevelopment { get; init; }
}

/// <summary>
/// The "pull request for data". Immutable: every transition produces a new instance with Version + 1 (R5).
/// </summary>
public sealed record ChangeSet
{
    public required Guid Id { get; init; }
    public required long Version { get; init; }
    public required ChangeSetStatus Status { get; init; }
    public required Principal Author { get; init; }
    public required InitiatorKind Initiator { get; init; }
    public required ActionCall Action { get; init; }
    public required Diff Diff { get; init; }
    public required string Fingerprint { get; init; }
    public required int RequiredApprovals { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset ExpiresAtUtc { get; init; }
    public IReadOnlyList<Approval> Approvals { get; init; } = [];
    public Guid? RevertOf { get; init; }

    /// <summary>Where the suggestion came from (ADR 0026 §5.4): set when it is made, from the server's side only, and never changed.</summary>
    public ChangeSetOrigin Origin { get; init; } = ChangeSetOrigin.None;

    /// <summary>A demo, a rehearsal or a try-out (<see cref="ChangeSetOrigin.IsTrial"/>): marked in every window, left out of the review record, never applied.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsTrial => Origin.IsTrial;

    /// <summary>A person asked to apply, or auto-apply was on when the last approval arrived; the sweeper applies only these (ADR 0005 §3).</summary>
    public bool ApplyRequested { get; init; }

    /// <summary>Transient apply failures so far and when the next attempt is due (ADR 0005 §4).</summary>
    public int Attempts { get; init; }
    public DateTimeOffset? NextAttemptAtUtc { get; init; }

    /// <summary>The diff of the apply run with real keys (ADR 0002): what actually happened, for undo, events and auditors.</summary>
    public Diff? AppliedDiff { get; init; }

    /// <summary>Hash of the semantic model the proposal was made against: what the agent and approvers were told the data means.</summary>
    public string? ModelHash { get; init; }
    public string? StatusReason { get; init; }

    /// <summary>
    /// Went stale at apply: the first difference between the proposal and the apply run, as data (ADR 0021 §4) - each person's
    /// sentence is written from it with their rights; the stored reason, the audit and the events never carry its values.
    /// </summary>
    public DataDifference? Moved { get; init; }

    /// <summary>The reason describes how the database is built: for people only; agents get a generic text (V2).</summary>
    public bool ReasonForPeopleOnly { get; init; }

    [JsonIgnore] // computed: never part of the stored suggestion
    public int ApproveCount => Approvals.Count(a => a.Decision == Decision.Approve);
}

/// <summary>A piece of text that shaped an agent run, by name and version, never its text (ADR 0026 §5.3).</summary>
public sealed record InstructionRef(string Source, string Id, int Version);

/// <summary>
/// Where a suggestion came from, written once at insert and refused to change (ADR 0026 §5.4). It is set only from the server's side
/// (a run's request, <see cref="ProposeOptions"/>), never from a tool's argument and never from an agent's HTTP body.
/// </summary>
public sealed record ChangeSetOrigin
{
    public static ChangeSetOrigin None { get; } = new();

    public bool IsTrial { get; init; }
    /// <summary>The instructions of the run, never null: a stored "Instructions": null reads as none.</summary>
    public IReadOnlyList<InstructionRef> Instructions { get => _instructions; init => _instructions = value ?? []; }
    private IReadOnlyList<InstructionRef> _instructions = [];
    public string? RunId { get; init; }
    public string? Trigger { get; init; }
    public Guid? CausedBy { get; init; }

    /// <summary>Whether this is the origin of a suggestion with nothing special about it. Computed: never stored, never hashed.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Same(this, None);

    /// <summary>Value comparison (a record would compare its list by reference): what the stores check before they write.</summary>
    /// <summary>What a store says when a write would change the origin.</summary>
    public const string UnchangeableText = "Where a suggestion came from (its trial mark and the instructions it was made with) is set when it is made and cannot be changed.";

    public static bool Same(ChangeSetOrigin a, ChangeSetOrigin b) =>
        a.IsTrial == b.IsTrial && a.RunId == b.RunId && a.Trigger == b.Trigger && a.CausedBy == b.CausedBy && a.Instructions.SequenceEqual(b.Instructions);
}

/// <summary>What the server says about a suggestion when it is made (ADR 0026 §5.4): never a tool's argument.</summary>
public sealed record ProposeOptions
{
    public bool IsTrial { get; init; }
    /// <summary>The instructions of the run, never null: a stored "Instructions": null reads as none.</summary>
    public IReadOnlyList<InstructionRef> Instructions { get => _instructions; init => _instructions = value ?? []; }
    private IReadOnlyList<InstructionRef> _instructions = [];
    public string? RunId { get; init; }
    public string? Trigger { get; init; }
    public Guid? CausedBy { get; init; }

    public ChangeSetOrigin ToOrigin() => new() { IsTrial = IsTrial, Instructions = Instructions, RunId = RunId, Trigger = Trigger, CausedBy = CausedBy };
}

/// <summary>
/// Append-only audit record, chained by hash to the previous entry of the same ChangeSet. How the hash is taken is
/// <c>AuditChain</c>'s rule for <see cref="HashVersion"/> (ADR 0029 §4).
/// </summary>
public sealed record AuditEntry(
    long Seq,
    Guid ChangeSetId,
    string Event,
    string ActorId,
    DateTimeOffset AtUtc,
    string PayloadJson,
    string PrevHash,
    string Hash)
{
    /// <summary>
    /// The version of the rule its hash was taken by. 1 when nothing says otherwise: an entry written before versions existed.
    /// A store keeps it with the entry and writes <c>AuditChain.Current</c> for a new one.
    /// </summary>
    public int HashVersion { get; init; } = 1;
}

/// <summary>
/// What moved between a proposal and its apply run (ADR 0021 §4). Kind: "was" (a value before the change differs), "would-be"
/// (the value the change writes differs), "gone" (the row is no longer changed), "field-gone", "field-new", "row-new", "effects".
/// </summary>
public sealed record DataDifference(string Kind, string Entity, string Key, bool AddedRow, string? Field = null, string? Proposed = null, string? Now = null);
