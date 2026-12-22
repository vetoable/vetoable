namespace Vetoable;

/// <summary>
/// The only place that answers "may this principal do X". Effective rights = host rights of the subject ∩ the agent's profile (R10).
/// The host authorizer never sees the agent: it is asked about the subject, so host code needs no delegation logic.
/// </summary>
public sealed class PermissionGate(IVetoableAuthorizer host, AgentProfiles profiles)
{
    // A customer proposes nothing through the gate, whatever the host's authorizer says (ADR 0016 §9: fail closed).
    public async Task<bool> CanProposeAsync(Principal p, ActionCall action, CancellationToken ct) =>
        p.Subject.Kind != PrincipalKind.Customer && AgentAllows(p, prof => prof.AllowsAction(action.ActionName)) && await host.CanProposeAsync(p.Subject, action, ct);

    public async Task<bool> CanUseActionAsync(Principal p, string actionName, CancellationToken ct) =>
        p.Subject.Kind != PrincipalKind.Customer && AgentAllows(p, prof => prof.AllowsAction(actionName)) && await host.CanUseActionAsync(p.Subject, actionName, ct);

    public async Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) =>
        AgentAllows(p, prof => prof.AllowsEntity(entity)) && await host.CanReadAsync(p.Subject, entity, ct);

    /// <summary>No agent involved: nothing to limit. An agent without a profile: denied.</summary>
    private bool AgentAllows(Principal p, Func<AgentProfile, bool> check) =>
        p.ActingAgent is not { } agent || (profiles.Find(agent.Id) is { } profile && check(profile));
}
