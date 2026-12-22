namespace Vetoable;

/// <summary>
/// What one agent may do, at most (least privilege). The agent's effective rights are always
/// "rights of the user it acts for" ∩ "its profile". An agent without a profile may do nothing, unless the one line's default
/// authorizer is in use and no profile is declared at all (ADR 0011 §3: <see cref="AgentProfiles.Default"/>).
/// </summary>
public sealed record AgentProfile(string AgentId, IReadOnlySet<string> Actions, IReadOnlySet<string>? Entities = null)
{
    /// <summary>Its name for people ("Northwind Assistant", ADR 0016 §18); without one, <see cref="AgentProfiles.NameOf"/> makes one from the id.</summary>
    public string? Name { get; init; }

    public bool AllowsAction(string actionName) => Actions.Contains(actionName);

    /// <summary>Null <see cref="Entities"/> means every entity the user may read.</summary>
    public bool AllowsEntity(string entity) => Entities is null || Entities.Contains(entity);
}

public sealed class AgentProfiles
{
    private readonly Dictionary<string, AgentProfile> _byId = new(StringComparer.Ordinal);

    /// <summary>Names Vetoable keeps for itself: "*" is the default profile's name in the API, "agent:default" the agent of its view.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) { "*", "agent:default", "runs", "chat" }; // runs, chat: /agents/runs, /agents/chat (ADR 0022)

    public AgentProfiles Add(AgentProfile profile)
    {
        if (Reserved.Contains(profile.AgentId))
            throw new ArgumentException($"'{profile.AgentId}' is a name Vetoable keeps for itself (the default profile, /agents/runs, /agents/chat); give the agent another id.");
        if (!_byId.TryAdd(profile.AgentId, profile)) throw new ArgumentException($"Profile for {profile.AgentId} is already registered.");
        return this;
    }

    public AgentProfiles Add(string agentId, IEnumerable<string> actions, IEnumerable<string>? entities = null, string? name = null) =>
        Add(new AgentProfile(agentId, actions.ToHashSet(StringComparer.Ordinal), entities?.ToHashSet(StringComparer.Ordinal)) { Name = name });

    /// <summary>
    /// An agent's name for people (ADR 0016 §18): its declared profile's name, else one made from its id ("agent:assistant"
    /// reads "Assistant", "agent:refund-bot" "Refund bot"). Windows show it as it is.
    /// </summary>
    public string NameOf(string agentId) => _byId.GetValueOrDefault(agentId)?.Name is { Length: > 0 } name ? name : FromId(agentId);

    public static string FromId(string agentId)
    {
        var bare = agentId.StartsWith("agent:", StringComparison.Ordinal) ? agentId["agent:".Length..] : agentId;
        var words = string.Join(' ', bare.Split(['-', '_', '.', ':', ' '], StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
        return words.Length == 0 ? agentId : char.ToUpperInvariant(words[0]) + words[1..];
    }

    public AgentProfile? Find(string agentId) => _byId.GetValueOrDefault(agentId) ?? (Default is { } d ? d with { AgentId = agentId } : null);

    public bool IsEmpty => _byId.Count == 0;

    /// <summary>The profiles declared in code or vetoable.json (the default one is <see cref="Default"/>).</summary>
    public IReadOnlyCollection<AgentProfile> Declared => _byId.Values;

    /// <summary>
    /// ADR 0011 §3: with no profiles declared, every agent gets this one - all actions but undo, every entity - and its rights
    /// are still capped by the person it acts for (an agent alone gets nothing from the default authorizer).
    /// </summary>
    public AgentProfile? Default { get; set; }
}

/// <summary>
/// A business rule the app wants people and agents to read ("refund exceeds what was paid").
/// Only these messages (and Vetoable's own) are shown to an agent; any other exception becomes a generic message.
/// </summary>
public class BusinessRuleException(string message) : InvalidOperationException(message);
