namespace Vetoable;

/// <summary>
/// The single place everything an agent sees passes through: the model, entities, diffs, errors.
/// Rule: hidden by default; shown only what the semantic model exposes AND the principal (user ∩ agent profile) may read.
/// Sensitive values are masked. Unreadable and unknown entities look the same, so the agent cannot probe what exists.
/// </summary>
public sealed class AgentView(SemanticModel model, PermissionGate gate, Principal principal, bool showRejectReasons = false, IRowScopeCheck? rows = null)
{
    public const string GenericError = "The action failed. People can see the details in the log.";
    public const string RejectedByAPerson = "A person rejected it. Ask the user before proposing it again.";
    private SemanticModel? _visible;

    public Principal Principal => principal;

    public async Task<SemanticModel> ModelAsync(CancellationToken ct)
    {
        if (_visible is not null) return _visible;
        var entities = new List<SemanticEntity>();
        foreach (var e in model.Entities)
            if (await gate.CanReadAsync(principal, e.Name, ct)) entities.Add(e);
        var names = entities.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var actions = new List<SemanticAction>();
        foreach (var a in model.Actions)
            if (await gate.CanUseActionAsync(principal, a.Name, ct)) actions.Add(a);
        return _visible = SemanticModelText.Create(
            entities.Select(e => e with { Relationships = e.Relationships.Where(r => names.Contains(r.Target)).ToList() }),
            actions);
    }

    public async Task<SemanticEntity> EntityAsync(string name, CancellationToken ct) =>
        (await ModelAsync(ct)).Entity(name) ?? throw new VetoableException($"Unknown entity '{name}'.");

    /// <summary>
    /// The diff as this agent may see it: only visible entities and fields, sensitive values masked.
    /// Changes the agent may not see are only counted, so it knows the action touches more than it can see.
    /// </summary>
    public async Task<AgentDiff> DiffAsync(Diff diff, CancellationToken ct)
    {
        var visible = await ModelAsync(ct);
        var shown = new List<EntityChange>();
        var hidden = false;
        foreach (var c in diff.Changes)
        {
            var e = visible.Entity(c.Entity); // not a pattern variable: Stryker's mutants of it do not compile (CS0165)
            if (e is null || rows is not null && !await rows.CanSeeChangeAsync(principal, c, ct)) { hidden = true; continue; } // an entity or a row outside the user's scope (ADR 0006)
            var fields = c.Fields
                .Select(f => (Change: f, Field: e.Fields.FirstOrDefault(x => x.Name == f.Field)))
                .Where(x => x.Field is not null) // hidden and shadow fields never leave
                .Select(x => x.Field!.Sensitive || PointsAtSecretKey(e, x.Field.Name)
                             || x.Change.Ref is { } target && visible.Entity(target) is null // a reference to a row it cannot see (E14)
                    ? new FieldChange(x.Change.Field, IVetoableQuery.Masked, IVetoableQuery.Masked)
                    : x.Change)
                .ToList();
            shown.Add(c with { Key = KeyIsSecret(c.Entity) ? IVetoableQuery.Masked : c.Key, Fields = fields, PlaceholderKey = null }); // no "+" convention (X13)
        }
        // Only THAT there are changes it cannot see, never how many (F5).
        return new AgentDiff(shown, hidden, diff.Effects.Select(x => x.Kind).ToList());
    }

    /// <summary>A key is secret if any key field is sensitive or not in the model (hidden) (N7).</summary>
    public bool KeyIsSecret(string entity) =>
        model.Entity(entity) is not { } e || !e.Fields.Any(f => f.IsKey) || e.Fields.Any(f => f.IsKey && f.Sensitive)
        || _visible is { } v && v.Entity(entity) is null; // the key of a row this principal may not read is secret too (X14)

    /// <summary>A foreign key whose target's key is secret reveals that key.</summary>
    private bool PointsAtSecretKey(SemanticEntity e, string field) =>
        (model.Entity(e.Name) ?? e).Relationships // the full model: the visible one drops relationships to hidden entities
            .Any(r => r.Kind == RelationshipKind.One && r.ForeignKey.Contains(field) && KeyIsSecret(r.Target));

    /// <summary>Checks a query before it runs: entity visible, filter and sort fields visible and not sensitive (no value oracle).</summary>
    public async Task<SemanticEntity> CheckQueryAsync(QueryRequest request, CancellationToken ct)
    {
        var e = await EntityAsync(request.Entity, ct);
        foreach (var name in request.Filters.Select(f => f.Field).Append(request.OrderBy).OfType<string>())
        {
            var f = e.Fields.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new VetoableException($"'{e.Name}' has no visible field '{name}'.");
            if (f.Sensitive || PointsAtSecretKey(e, f.Name)) // a FK to a secret key is as secret as the key (X15)
                throw new VetoableForbiddenException($"'{e.Name}.{f.Name}' is sensitive: it cannot be used to filter or sort.");
        }
        return e;
    }

    /// <summary>Rows as this agent may see them: only visible fields, sensitive values masked.</summary>
    public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> RowsAsync(string entity, IEnumerable<IReadOnlyDictionary<string, object?>> rows, CancellationToken ct)
    {
        var e = await EntityAsync(entity, ct);
        return rows.Select(r => (IReadOnlyDictionary<string, object?>)e.Fields.ToDictionary(
            f => f.Name,
            f => f.Sensitive || PointsAtSecretKey(e, f.Name) ? IVetoableQuery.Masked : r.GetValueOrDefault(f.Name))).ToList();
    }

    /// <summary>A ChangeSet as this agent may see it: status, approvals, a reason written for people, the visible diff.</summary>
    public async Task<AgentChangeSet> ChangeSetAsync(ChangeSet cs, CancellationToken ct) => new(
        cs.Id, cs.Status.ToString(), cs.RequiredApprovals, cs.ApproveCount,
        cs.Status is ChangeSetStatus.Failed or ChangeSetStatus.Stale or ChangeSetStatus.Expired or ChangeSetStatus.Rejected
            ? (cs.ReasonForPeopleOnly ? GenericError
               : cs.Status == ChangeSetStatus.Rejected && !showRejectReasons ? RejectedByAPerson // free text of a person (A4)
               : cs.StatusReason) // E4, V2
            : null,
        await DiffAsync(cs.Diff, ct),
        cs.Status == ChangeSetStatus.Pending ? "Waiting for human approval. You cannot approve it." : null);

    /// <summary>Only messages written for people: Vetoable's own and the app's BusinessRuleException. Everything else is generic.</summary>
    public static string SafeError(Exception ex) => ex switch
    {
        VetoablePeopleOnlyException => GenericError,
        VetoableException or BusinessRuleException => ex.Message,
        _ => GenericError,
    };
}

public sealed record AgentChangeSet(Guid ChangeSetId, string Status, int RequiredApprovals, int Approvals, string? Reason, AgentDiff Diff, string? Note);

public sealed record AgentDiff(IReadOnlyList<EntityChange> Changes, bool HasChangesYouCannotSee, IReadOnlyList<string> EffectKinds);
