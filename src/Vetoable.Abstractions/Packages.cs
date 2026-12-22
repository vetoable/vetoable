using System.Text.RegularExpressions;

namespace Vetoable;

/// <summary>
/// The version of the contracts a package builds on (ADR 0026 point 11), in two numbers. <see cref="Breaking"/> is raised when a contract
/// changes in a way that breaks a package built for the older one: it must match. <see cref="Additive"/> is raised when a seam is added
/// without breaking any: a package says the level it needs, and any core at that level or above serves it, so core 0.2's seams can
/// arrive without breaking a package built for 0.1.
/// </summary>
public static class VetoableSeam
{
    // static readonly, never const: a const is copied into the package's own build, and then Require would compare the package with itself (ADR 0026 point 25).
    /// <summary>The breaking version of the running core.</summary>
    public static readonly int Breaking = 1;

    /// <summary>The additive level of the running core. 2: the gaps the first package found (ADR 0026 points 18 to 28); 3: points 29 to 31.</summary>
    public static readonly int Additive = 3;

    /// <summary>Throws a plain message when this core cannot serve a package built for <paramref name="breaking"/> that needs at least <paramref name="additive"/>.</summary>
    public static void Require(string packageId, int breaking, int additive = 1)
    {
        if (breaking != Breaking)
            throw new InvalidOperationException($"Package '{packageId}' was built for extension version {breaking}, but this Vetoable core has {Breaking}. "
                + (breaking < Breaking ? "Update the package." : "Update Vetoable.") + " Nothing was changed.");
        if (additive > Additive)
            throw new InvalidOperationException($"Package '{packageId}' needs extension level {additive}, but this Vetoable core has {Additive}. Update Vetoable. Nothing was changed.");
    }
}

/// <summary>
/// A package that extends Vetoable (ADR 0026): who it is, what it offers, which named rights it declares. Registered with
/// <c>AddVetoablePackage</c>; <c>/meta</c> lists it so the console can show or hide what it brings. It gives a package no power of
/// its own: what it may do is only what the extension points allow.
/// </summary>
public interface IVetoablePackage
{
    /// <summary>Lower-case letters and digits, 2 to 24, starting with a letter ("pro"). Prefix of its tables and audit events.</summary>
    string PackageId { get; }

    /// <summary>The name for people ("Vetoable Pro").</summary>
    string Name { get; }

    /// <summary>The package's own version, as text.</summary>
    string Version { get; }

    /// <summary>What it offers, as short names the console can test ("lessons", "rollback").</summary>
    IReadOnlyList<string> Features { get; }

    /// <summary>The named rights it declares ("lessons.manage"); false for everyone until the host says who.</summary>
    IReadOnlyList<string> Rights => [];

    /// <summary>
    /// The services whose [AgentAction] methods are this package's actions (ADR 0026 point 6): the same as <c>AddPackageActions</c>, so
    /// a package registers everything in one call (<c>AddVetoablePackage</c>), before or after <c>AddVetoable</c>.
    /// </summary>
    IReadOnlyList<Type> ActionServices => [];
}

/// <summary>The rules for a package's names, checked where it is registered.</summary>
public static partial class VetoablePackageRules
{
    [GeneratedRegex("^[a-z][a-z0-9]{1,23}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[a-z][a-z0-9]{1,23}\\.[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex RightPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,63}$")]
    private static partial Regex NamePattern();

    /// <summary>
    /// The first segments of Vetoable's own routes under <c>/vetoable</c>, and the ones kept for later: no package may take one as its
    /// id, or its endpoints would shadow the core's. A test maps every endpoint and checks each real segment is on this list.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedIds = new HashSet<string>(StringComparer.Ordinal)
    {
        "agents", "assistant", "audit", "changes", "changesets", "chat", "console", "events", "ext", "extensions", "health", "meta", "packages",
        "questions", "records", "review-record", "runs", "settings", "ui",
    };

    public static bool IsValidId(string id) => IdPattern().IsMatch(id) && !ReservedIds.Contains(id);

    /// <summary>An event's name after the package id and the dot.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>The shape of a named right: "lessons.manage".</summary>
    public static bool IsValidRight(string right) => RightPattern().IsMatch(right);

    public static void Check(IVetoablePackage p)
    {
        if (!IsValidId(p.PackageId)) throw new InvalidOperationException($"Package id '{p.PackageId}' must be 2 to 24 lower-case letters and digits, starting with a letter, and not a route of Vetoable's own ({string.Join(", ", ReservedIds.Order())}).");
        foreach (var right in p.Rights)
            if (!IsValidRight(right)) throw new InvalidOperationException($"Package '{p.PackageId}' declares the right '{right}': a right is like \"lessons.manage\".");
    }
}

/// <summary>
/// An entry a package writes into the audit chain (ADR 0026 §5.8): its event starts with the package id and a dot ("pro.LessonSwitchedOff").
/// A core event never has a dot, so such an entry can never be taken for a decision, and it moves no version of a change set.
/// </summary>
public static class PackageAudit
{
    public const int MaxPayload = 4000;

    public static bool IsPackageEvent(string auditEvent) => auditEvent.Contains('.', StringComparison.Ordinal);

    /// <summary>The package id of an event ("pro" of "pro.LessonSwitchedOff"); null for a core event.</summary>
    public static string? PackageOf(string auditEvent) => auditEvent.IndexOf('.') is var at and > 0 ? auditEvent[..at] : null;
}

/// <summary>What the audit chain's version count rules out: an entry that moves no version of a change set.</summary>
public static class AuditEvents
{
    /// <summary>A question (ADR 0023) or an entry of a package (ADR 0026 point 8): in a change set's chain, but not one of its transitions.</summary>
    public static bool MovesNoVersion(string auditEvent) => QuestionAudit.IsQuestion(auditEvent) || PackageAudit.IsPackageEvent(auditEvent);
}

/// <summary>The audit entry a package asks to have written: about a subject (a lesson, a rule, a change set), by an actor.</summary>
/// <param name="SubjectId">The chain the entry joins: a change set's id, or any Guid the package keeps (its own row's).</param>
public sealed record PackageAuditDraft(Guid SubjectId, string Event, string Actor, string PayloadJson, DateTimeOffset? AtUtc = null);

/// <summary>Where a package says in people's words what its audit events mean, for History and the audit feed.</summary>
public interface IAuditWords
{
    /// <summary>The sentence for one of the package's entries; null: show the event name.</summary>
    string? Sentence(string auditEvent, string payloadJson);
}

/// <summary>
/// Which entities belong to a package, and the named rights that cover reading them (ADR 0026 point 6). The host's <c>CanReadAsync</c>
/// has never heard of a package's entity, so for these entities only, holding the named right of one of the package's actions is the right
/// to read its rows. It never widens the reading of the app's own entities.
/// </summary>
public interface IPackageEntityMap
{
    /// <summary>The named rights of the package that owns <paramref name="entity"/>; null when no package owns it (the host decides).</summary>
    IReadOnlyList<string>? RightsOf(string entity);

    /// <summary>
    /// Inside a change of <paramref name="action"/>: the one right and resource that read <paramref name="entity"/> (the action's own, with the
    /// resource its call names), when the action belongs to the package that owns the entity; else null (ADR 0026 point 19). A null
    /// <c>Resource</c> means the call names none although its action declared one: nobody reads those rows.
    /// </summary>
    (string Right, string? Resource)? RightWithin(string entity, ActionCall action) => null;

    /// <summary>People's words for a package's entity (ADR 0026 point 21); null when no package owns it or it says nothing.</summary>
    PackageEntityWords? WordsOf(string entity) => null;
}

/// <summary>What a package says about an entity of its own: its label, its fields' labels and the fields the card leaves out.</summary>
public sealed record PackageEntityWords(string? Label, IReadOnlyDictionary<string, string> FieldLabels, IReadOnlySet<string> Technical, bool TechnicalEntity = false);

/// <summary>
/// The authorizer the core asks about reading: the host's, except that a package's own entities are read by the named rights of its
/// actions. It forwards every other question unchanged. A test checks that it forwards every method of <see cref="IVetoableAuthorizer"/>.
/// </summary>
public sealed class PackageAwareAuthorizer(IVetoableAuthorizer host, IPackageEntityMap map, ActionCall? within = null) : IVetoableAuthorizer
{
    public static IVetoableAuthorizer Wrap(IVetoableAuthorizer host, IPackageEntityMap? map) =>
        map is null || host is PackageAwareAuthorizer ? host : new PackageAwareAuthorizer(host, map);

    /// <summary>
    /// The same, for reading the rows of one change: a package's rows in a change of the package's own action are read by that action's right with the
    /// resource its call names (ADR 0026 point 19), so the right for one resource does not open the rows about another.
    /// </summary>
    public static IVetoableAuthorizer Wrap(IVetoableAuthorizer host, IPackageEntityMap? map, ActionCall within) =>
        map is null ? host : new PackageAwareAuthorizer(host is PackageAwareAuthorizer inner ? inner.Host : host, map, within);

    private IVetoableAuthorizer Host => host;

    public async Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct)
    {
        if (map.RightsOf(entity) is not { Count: > 0 } rights) return await host.CanReadAsync(principal, entity, ct);
        if (principal.Kind != PrincipalKind.Human || principal.Actor is not null) return false; // a package's rows are people's
        if (within is not null)
        {
            if (map.RightWithin(entity, within) is { } one)
                return one.Resource is not null && await host.CanAsync(principal, one.Right, one.Resource, ct);
        }
        foreach (var right in rights) if (await host.CanAsync(principal, right, null, ct)) return true;
        return false;
    }

    public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => host.CanProposeAsync(principal, action, ct);
    public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => host.CanApproveAsync(approver, changeSet, ct);
    public Task<bool> CanUseActionAsync(Principal principal, string actionName, CancellationToken ct) => host.CanUseActionAsync(principal, actionName, ct);
    public Task<bool> CanReadAuditAsync(Principal person, CancellationToken ct) => host.CanReadAuditAsync(person, ct);
    public Task<bool> CanViewAgentRunsAsync(Principal person, CancellationToken ct) => host.CanViewAgentRunsAsync(person, ct);
    public Task<bool> CanViewReviewRecordAsync(Principal person, CancellationToken ct) => host.CanViewReviewRecordAsync(person, ct);
    public Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => host.CanAdministerAsync(person, ct);
    public Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => host.CanViewSettingsAsync(person, ct);
    public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) => host.CanReadSensitiveAsync(person, entity, field, ct);
    public Task<bool> CanAsync(Principal person, string right, string? resource, CancellationToken ct) => host.CanAsync(person, right, resource, ct);
}
