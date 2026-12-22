using Microsoft.Extensions.Configuration;

namespace Vetoable;

/// <summary>
/// The safe default when the host registers no authorizer (ADR 0011 §3): a signed-in person may read and propose; approvers are
/// the ids in <c>Vetoable:Approvers</c> (none: nothing can be approved); an agent acting alone may do nothing. Agents acting for
/// a person get that person's rights capped by their profile; only people approve and apply.
/// </summary>
public sealed class DefaultVetoableAuthorizer : IVetoableAuthorizer
{
    private readonly HashSet<string> _approvers;
    private readonly VetoableAccessLists _lists;

    public DefaultVetoableAuthorizer(IConfiguration? configuration, VetoableHealth? health = null)
    {
        _lists = new VetoableAccessLists(configuration);
        _approvers = VetoableAccessLists.Read(configuration, VetoableAccessLists.ApproversKey);
        if (_approvers.Count == 0)
            health?.Warn("No approvers: set Vetoable:Approvers (user ids) in the configuration, or register an IVetoableAuthorizer. Until then nothing can be approved.");
    }

    public IReadOnlySet<string> Approvers => _approvers;

    /// <summary>The lists as this authorizer read them when it was made: what is in force (the settings page, ADR 0030).</summary>
    internal VetoableAccessLists Lists => _lists;

    private static bool Person(Principal p) => p.Kind == PrincipalKind.Human;

    public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => Task.FromResult(Person(principal));
    public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) =>
        Task.FromResult(Person(approver) && approver.Actor is null && _approvers.Contains(approver.Id));
    public Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct) => Task.FromResult(Person(principal));
    public Task<bool> CanUseActionAsync(Principal principal, string actionName, CancellationToken ct) => Task.FromResult(Person(principal));
    public Task<bool> CanReadAuditAsync(Principal person, CancellationToken ct) => Task.FromResult(_lists.IsAuditor(person));
    public Task<bool> CanViewAgentRunsAsync(Principal person, CancellationToken ct) => Task.FromResult(_lists.IsAgentOperator(person));
    public Task<bool> CanViewReviewRecordAsync(Principal person, CancellationToken ct) => Task.FromResult(_lists.IsReviewRecordViewer(person));
    public Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => Task.FromResult(_lists.IsAdmin(person));
    public Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => Task.FromResult(_lists.IsSettingsViewer(person) || _lists.IsAdmin(person)); // ADR 0030 §2
    public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) => Task.FromResult(_lists.IsSensitiveReader(person));
    public Task<bool> CanAsync(Principal person, string right, string? resource, CancellationToken ct) => Task.FromResult(_lists.HasRight(person, right));
}

/// <summary>
/// The id lists in the configuration that open Vetoable's closed rights (ADR 0016 §3): <c>Vetoable:Auditors</c>, ... An array
/// or one comma-separated value; empty or missing: nobody. Only a person acting alone is ever on a list.
/// </summary>
public sealed class VetoableAccessLists(IConfiguration? configuration)
{
    public const string ApproversKey = "Vetoable:Approvers", AuditorsKey = "Vetoable:Auditors", AgentOperatorsKey = "Vetoable:AgentOperators", ReviewRecordViewersKey = "Vetoable:ReviewRecordViewers", AdminsKey = "Vetoable:Admins",
        SensitiveReadersKey = "Vetoable:SensitiveReaders", SettingsViewersKey = "Vetoable:SettingsViewers";

    private readonly HashSet<string> _auditors = Read(configuration, AuditorsKey);
    private readonly HashSet<string> _operators = Read(configuration, AgentOperatorsKey);
    private readonly HashSet<string> _reviewers = Read(configuration, ReviewRecordViewersKey);
    private readonly HashSet<string> _admins = Read(configuration, AdminsKey);
    private readonly HashSet<string> _sensitiveReaders = Read(configuration, SensitiveReadersKey);
    private readonly HashSet<string> _settingsViewers = Read(configuration, SettingsViewersKey);

    public bool IsAuditor(Principal p) => IsPersonAlone(p) && _auditors.Contains(p.Id);
    public bool IsAgentOperator(Principal p) => IsPersonAlone(p) && _operators.Contains(p.Id);
    public bool IsReviewRecordViewer(Principal p) => IsPersonAlone(p) && _reviewers.Contains(p.Id);
    public bool IsAdmin(Principal p) => IsPersonAlone(p) && _admins.Contains(p.Id);
    public bool IsSensitiveReader(Principal p) => IsPersonAlone(p) && _sensitiveReaders.Contains(p.Id);

    /// <summary>On <c>Vetoable:SettingsViewers</c> (ADR 0030). The built-in authorizers also let an admin view settings.</summary>
    public bool IsSettingsViewer(Principal p) => IsPersonAlone(p) && _settingsViewers.Contains(p.Id);

    /// <summary>A right a component declared (ADR 0026 §5.8): the ids in <c>Vetoable:Rights:&lt;name&gt;</c>; only a person acting alone; false when nobody is listed.</summary>
    public bool HasRight(Principal p, string right) =>
        IsPersonAlone(p) && VetoablePackageRules.IsValidRight(right) && Read(configuration, RightsPrefix + right).Contains(p.Id);

    public const string RightsPrefix = "Vetoable:Rights:";

    /// <summary>The ids on one of the lists as they were read here; a named right's list (<c>Vetoable:Rights:&lt;name&gt;</c>) as the configuration has it now, as <see cref="HasRight"/> reads it.</summary>
    internal IReadOnlySet<string> Of(string key) => key switch
    {
        AuditorsKey => _auditors,
        AgentOperatorsKey => _operators,
        ReviewRecordViewersKey => _reviewers,
        AdminsKey => _admins,
        SensitiveReadersKey => _sensitiveReaders,
        SettingsViewersKey => _settingsViewers,
        _ => Read(configuration, key),
    };

    public static bool IsPersonAlone(Principal p) => p.Kind == PrincipalKind.Human && p.Actor is null;

    public static HashSet<string> Read(IConfiguration? configuration, string key)
    {
        var section = configuration?.GetSection(key);
        var list = section?.GetChildren().Select(c => c.Value).OfType<string>().ToList() ?? [];
        if (list.Count == 0 && section?.Value is { Length: > 0 } csv) list = csv.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        return list.ToHashSet(StringComparer.Ordinal);
    }
}

