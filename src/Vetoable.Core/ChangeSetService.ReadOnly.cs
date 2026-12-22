namespace Vetoable;

/// <summary>
/// Read-only for assistants (ADR 0033): an entity declared <c>[AgentReadOnly]</c> or <c>"readOnly": true</c> is never created, changed or
/// deleted by an assistant's suggestion, whatever action the suggestion runs. Asked here, by the single writer of suggestions, so
/// every way to make one (the MCP tools, the built-in agent, the HTTP API, a preview) meets the same rule; and asked again before an apply.
/// </summary>
public sealed partial class ChangeSetService
{
    /// <summary>
    /// What is declared, by the name a diff carries: an entity declared read-only (itself or a class it derives from), and a link
    /// table with a read-only entity at one of its ends. Set by Vetoable's own registration, from the app's model, hidden entities
    /// included; without it (the core alone) the semantic model's entities are asked.
    /// </summary>
    internal Func<IReadOnlyDictionary<string, ReadOnlyDeclaration>>? ReadOnlyForAssistants { get; set; }

    /// <summary>
    /// A suggestion is an assistant's when an assistant is its author or acts for its author, or when the caller says an agent
    /// started it. A person who asks for a change themselves is not an assistant, whatever the entity.
    /// </summary>
    private static bool IsAssistants(Principal author, InitiatorKind initiator) => author.ActingAgent is not null || initiator == InitiatorKind.Agent;

    private ReadOnlyDeclaration? ReadOnlyTouched(Diff diff)
    {
        var declared = ReadOnlyForAssistants?.Invoke();
        foreach (var change in diff.Changes) // every kind: a row created, changed or deleted, and a link row added or removed
        {
            if (declared is not null) { if (declared.TryGetValue(change.Entity, out var found)) return found; }
            else if (semanticModel?.Entity(change.Entity) is { ReadOnly: true } entity) return new(entity.Name, change.Entity, Link: false, [entity.Name]);
        }
        return null;
    }

    /// <summary>
    /// The refusal for an assistant's suggestion whose diff touches a read-only entity, or null. The sentence names the entity, and for
    /// a link also the link table, whose name is made of the names at its ends. So it is for people only unless the assistant may know
    /// every entity the sentence gives away: the read-only one and, for a link, every end of the link (none hidden, none outside what
    /// the assistant or its person may read).
    /// </summary>
    private async Task<(string Reason, bool ForPeopleOnly)?> ReadOnlyRefusalAsync(Principal author, InitiatorKind initiator, Diff diff, CancellationToken ct)
    {
        if (!IsAssistants(author, initiator) || ReadOnlyTouched(diff) is not { } touched) return null;
        var known = true;
        foreach (var named in touched.Names.Append(touched.Entity).Distinct(StringComparer.Ordinal))
            known = known && (semanticModel is null || semanticModel.Entity(named) is not null) && await _gate.CanReadAsync(author, named, ct);
        return (touched.Refusal, !known);
    }
}

/// <summary>
/// One name a diff can carry that stands for a read-only entity: the entity itself, a class derived from it, or a link table at one of
/// whose ends it is. <paramref name="Names"/>: every entity the refusal's sentence gives away - the entity, the class the row was
/// changed as, and for a link every end of the link table (its name is made of theirs).
/// </summary>
internal sealed record ReadOnlyDeclaration(string Entity, string ChangedAs, bool Link, IReadOnlyList<string> Names)
{
    public string Refusal => Link
        ? $"An assistant may not change what {Entity} is linked to ({ChangedAs}): {Entity} is read-only for assistants. A person can ask for this change themselves."
        : $"An assistant may not change {Entity}: it is read-only for assistants. A person can ask for this change themselves.";
}
