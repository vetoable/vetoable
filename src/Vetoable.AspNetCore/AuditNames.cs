using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>
/// Who wrote an audit entry, by name (ADR 0016 §18): the person by the chain of §11 (<see cref="PeopleNames"/>), the agent
/// that acted for them by its display name, "Vetoable" for the system. The entry's actor id - part of its hash - stays as it is.
/// </summary>
internal sealed class AuditNames(IServiceProvider sp)
{
    public const string System = "Vetoable";
    private readonly PeopleNames _people = new(sp);
    private readonly AgentProfiles? _agents = sp.GetService<AgentProfiles>();

    public async Task<AuditEntryView> NameAsync(AuditEntryView e, CancellationToken ct)
    {
        var (person, agent) = Split(e.Actor);
        var name = person == ChangeSetService.SystemPrincipal.Id ? System : await _people.OfAsync(Principal.Human(person), ct);
        var sentence = PackageAudit.IsPackageEvent(e.Event) ? sp.GetServices<IAuditWords>().Select(w => w.Sentence(e.Event, e.PayloadJson)).FirstOrDefault(s => s is not null) : null;
        var package = PackageAudit.PackageOf(e.Event) is { } id ? sp.GetServices<IVetoablePackage>().FirstOrDefault(p => p.PackageId == id)?.Name ?? id : null;
        return e with { ActorName = name, ActorAgent = agent is null ? null : AgentName(_agents, agent), Sentence = sentence, Package = package };
    }

    public async Task<List<AuditEntryView>> NameAsync(IEnumerable<AuditEntryView> entries, CancellationToken ct)
    {
        var named = new List<AuditEntryView>();
        foreach (var e in entries) named.Add(await NameAsync(e, ct));
        return named;
    }

    /// <summary>An agent's display name: its profile's, else one made from its id.</summary>
    public static string AgentName(AgentProfiles? profiles, string agentId) => profiles?.NameOf(agentId) ?? AgentProfiles.FromId(agentId);

    /// <summary>"sam via agent:assistant" → ("sam", "agent:assistant"); "priya" → ("priya", null) - as <see cref="Principal.AuditId"/> writes it.</summary>
    public static (string Person, string? Agent) Split(string actor) =>
        actor.IndexOf(" via ", StringComparison.Ordinal) is var at and >= 0 ? (actor[..at], actor[(at + 5)..]) : (actor, null);
}
