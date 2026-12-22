namespace Vetoable;

public class VetoableException(string message) : Exception(message);

/// <summary>
/// A refusal whose text names how the database is built (tables, triggers, columns, hidden entities). People read it in the log
/// and the ChangeSet; an agent gets one generic text (ADR 0004 §8, F7/E10).
/// </summary>
public sealed class VetoablePeopleOnlyException(string message) : VetoableException(message);

/// <summary>
/// Another writer changed the ChangeSet first (R5). The caller should reload and show the current state. This is the one a host
/// catches around its own calls to <see cref="ChangeSetService"/>; <see cref="VetoableConflictException"/> is never thrown by Vetoable.
/// </summary>
public sealed class ConcurrencyConflictException(Guid id) : VetoableException($"ChangeSet {id} was changed by someone else.");

public sealed class VetoableForbiddenException(string message) : VetoableException(message);

/// <summary>
/// For the endpoints of a package (ADR 0026 point 23): what was asked for is not there, or the person may not see it. The core's endpoint
/// wrapper answers 404 in Vetoable's problem shape.
/// </summary>
public sealed class VetoableNotFoundException(string message) : VetoableException(message);

/// <summary>
/// For the endpoints of a package: another writer got there first. Answered as 409. A package throws it; Vetoable itself never
/// does. A host that calls <see cref="ChangeSetService"/> catches <see cref="ConcurrencyConflictException"/> instead.
/// </summary>
public sealed class VetoableConflictException(string message) : VetoableException(message);

/// <summary>For the endpoints of a package: the caller decided on a version that moved on (If-Match). Answered as 412, code <c>version-mismatch</c>.</summary>
public sealed class VetoablePreconditionFailedException(string message) : VetoableException(message);

/// <summary>
/// The suggestion's audit chain holds an entry this version does not know (an event, or a hash version, added by a later
/// version). This version refuses to act on it and changes nothing: it is not a failure of the suggestion (ADR 0029 §9).
/// </summary>
public sealed class WrittenByNewerVersionException(Guid id)
    : VetoableException($"Suggestion {id} was written by a newer version of Vetoable, or it was edited; nothing was changed. Update Vetoable to act on it.");

/// <summary>
/// The caller decided on a version that is no longer the stored one (If-Match, ADR 0015 §5). Nothing was written; the caller
/// should show the current state.
/// </summary>
public sealed class VersionMismatchException(Guid id, long expected, long actual)
    : VetoableException($"ChangeSet {id} changed since you saw it (version {expected}, now {actual}).")
{
    public long Expected => expected;
    public long Actual => actual;
}

public sealed class InvalidTransitionException(Guid id, ChangeSetStatus status, string transition)
    : VetoableException($"ChangeSet {id} is {status}; '{transition}' is not allowed.");

public sealed record VetoableOptions
{
    /// <summary>
    /// Only for local demos: lets the author decide on their own suggestion (R2). It works only when <see cref="EnvironmentName"/> is
    /// Development: anywhere else the app stops at startup. Every such decision is marked in the approval and its audit entry (ADR 0029 §7).
    /// </summary>
    public bool AllowSelfApprovalInDevelopment { get; init; }

    /// <summary>
    /// The environment ("Development", "Production"), ONLY for a process with no host (no <c>IHostEnvironment</c>): a console
    /// tool, a test. Where there is a host, <c>AddVetoable</c> overwrites this with the host's own environment, whatever is set
    /// here. Null: the DOTNET_ENVIRONMENT variable, then ASPNETCORE_ENVIRONMENT, then Production, as a host decides it.
    /// </summary>
    public string? EnvironmentName { get; init; }

    public const string Development = "Development";

    /// <summary>The environment the options are used in (<see cref="EnvironmentName"/>, else the host's variables, else Production).</summary>
    public string EffectiveEnvironment => EnvironmentName
        ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";

    /// <summary>The plain message when self-approval is switched on outside Development, or null: asked at startup and by the service itself.</summary>
    public string? SelfApprovalRefusal => AllowSelfApprovalInDevelopment && !string.Equals(EffectiveEnvironment, Development, StringComparison.OrdinalIgnoreCase)
        ? $"AllowSelfApprovalInDevelopment is on, but this is the '{EffectiveEnvironment}' environment. The author may approve their own suggestion only in Development; switch it off."
        : null;

    /// <summary>Apply synchronously when the last required approval arrives.</summary>
    public bool AutoApplyOnFinalApproval { get; init; } = true;

    /// <summary>Transient apply failures before the ChangeSet is given up as Failed (ADR 0005 §3-§4).</summary>
    public int MaxApplyAttempts { get; init; } = 5;

    /// <summary>
    /// How long one runner holds the apply of a suggestion (ADR 0032): nobody else starts applying it before the runner ends
    /// its attempt or this time is up. Longer than your slowest action; after a crash in the middle of an apply the suggestion
    /// waits this long before it is applied again. At most 30 minutes: a longer value is read as 30 minutes. At least
    /// <see cref="ShortestApplyLease"/> (1 second): with less, zero or a negative time no claim would ever hold and two applies could
    /// overlap again, so Vetoable does not start (<see cref="ApplyLeaseRefusal"/>).
    /// </summary>
    public TimeSpan ApplyLease { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The lease in force: <see cref="ApplyLease"/>, and never more than half of what a stored claim is believed for (<see cref="IApplyClaims.LongestHeld"/>).</summary>
    /// <summary>The shortest <see cref="ApplyLease"/> Vetoable starts with.</summary>
    public static TimeSpan ShortestApplyLease => TimeSpan.FromSeconds(1);

    /// <summary>The plain message when <see cref="ApplyLease"/> is too short to hold anything, or null: asked at startup and by the service itself.</summary>
    public string? ApplyLeaseRefusal => ApplyLease < ShortestApplyLease
        ? $"ApplyLease is {ApplyLease}. It is how long one runner holds a suggestion it is applying, so that the action's method does not run twice; it must be at least {ShortestApplyLease.TotalSeconds:0} second, and longer than your slowest action (the default is 2 minutes)."
        : null;

    internal TimeSpan EffectiveApplyLease => ApplyLease > IApplyClaims.LongestHeld / 2 ? IApplyClaims.LongestHeld / 2 : ApplyLease;

    /// <summary>
    /// The reason an approver types when rejecting is free text and may name data the agent may not read, so agents get only
    /// "rejected" unless the host turns this on (decision of 09.12.2026, sprint 2 retro A4).
    /// </summary>
    public bool ShowRejectReasonsToAgents { get; init; }

    /// <summary>The app's currency (ISO 4217, "USD"): people see money fields and arguments in it (ADR 0016 §5). Null: plain amounts.</summary>
    public string? Currency { get; init; }

    /// <summary>
    /// Whether Vetoable upgrades its own tables when it finds an older schema version (ADR 0025). On by default; switch it off when
    /// your DBA or pipeline runs DDL: the app then stops with a message that names the script (<c>vetoable upgrade --script</c>).
    /// </summary>
    public bool UpgradeTables { get; init; } = true;
}
