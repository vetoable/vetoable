using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Direct edits (ADR 0019 §4): <c>vetoable.update_fields</c> changes only fields marked <c>directEdit</c> / [DirectEdit], and
/// exists only when one is marked. A marked field must be one the action can edit; the overlap with the app's own actions is
/// said, never blocked.
/// </summary>
internal static class DirectEdits
{
    /// <summary>
    /// At registration, before the EF model exists: does vetoable.json mark a field, or does an entity the context exposes
    /// (a DbSet) carry [DirectEdit]? Checked against the model at startup (<see cref="Check"/>).
    /// </summary>
    public static bool Declared(Type context, VetoableJson? json) =>
        json?.Entities.Values.Any(e => e.Fields.Values.Any(f => f.DirectEdit == true)) == true
        || context.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(p => p.PropertyType.GetGenericArguments()[0])
            .Any(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => p.GetCustomAttribute<DirectEditAttribute>() is not null));

    /// <summary>Is the field marked, by the attribute or vetoable.json (the same fact said differently stops startup)?</summary>
    internal static bool Marked(string entity, IProperty p, VetoableJson? json) =>
        VetoableJson.Flag($"Field '{entity}.{p.Name}' directEdit", p.PropertyInfo?.GetCustomAttribute<DirectEditAttribute>() is not null,
            json?.Field(entity, p.Name)?.DirectEdit);

    /// <summary>A marked field the agents' model does not have, or cannot edit, is a contradiction: said at startup.</summary>
    internal static void RequireEditable(IEnumerable<IEntityType> candidates, IReadOnlyList<SemanticEntity> entities, VetoableJson? json)
    {
        foreach (var t in candidates)
        foreach (var p in t.GetProperties().Where(p => !p.IsShadowProperty()))
        {
            var name = t.ClrType.Name;
            if (!Marked(name, p, json)) continue;
            var field = entities.FirstOrDefault(e => e.Name == name)?.Fields.FirstOrDefault(f => f.Name == p.Name);
            var why = field is null ? "it is hidden or not shown" : field.IsKey ? "it is a key" : field.ReadOnly ? "it is read-only" : null;
            if (why is not null)
                throw new InvalidOperationException($"{name}.{p.Name} is marked directEdit, but {why}. Remove one of the two.");
        }
    }

    /// <summary>
    /// The model against registration: vetoable.update_fields was registered exactly when a field is marked. Then a note per
    /// entity whose direct-edit fields an action of the app also changes (an argument [RefersTo] the entity).
    /// </summary>
    internal static void Check(SemanticModel model, ActionRegistry registry, VetoableHealth health, AgentProfiles? profiles = null)
    {
        var registered = registry.Actions.Any(a => a.Name == UpdateFieldsAction.Name);
        // A profile (in code or vetoable.json) that counts on the field edit, which does not exist without a marked field.
        if (!registered)
            foreach (var p in profiles?.Declared.Where(p => p.AllowsAction(UpdateFieldsAction.Name)) ?? [])
                health.Warn($"The profile of {p.AgentId} names {UpdateFieldsAction.Name}, but no field is marked directEdit, so that agent has no field edit. "
                            + "Mark the fields it may edit (\"directEdit\": true in vetoable.json, or [DirectEdit]) or take it out of the profile.");
        var marked = model.Entities.Where(e => e.Fields.Any(f => f.DirectEdit)).ToList();
        if (marked.Count > 0 && !registered)
            throw new InvalidOperationException($"[DirectEdit] is on {marked[0].Name}, which the context does not expose as a DbSet. Add a DbSet or say \"directEdit\": true in vetoable.json.");
        foreach (var e in marked)
        {
            var actions = registry.Actions.Where(a => a.Name != UpdateFieldsAction.Name && a.Name != RevertAction.Name
                    && a.Method.GetParameters().Any(p => p.GetCustomAttributes(true).OfType<IRefersTo>().Any(r => r.Entity.Name == e.Name)))
                .Select(a => a.Name).Order(StringComparer.Ordinal).ToList();
            if (actions.Count == 0) continue;
            var fields = e.Fields.Where(f => f.DirectEdit).Select(f => f.Name).ToList();
            health.Note($"{e.Name}: {And(fields)} {(fields.Count == 1 ? "is" : "are")} edited directly and also through {And(actions)}. "
                        + "A direct edit does not run those actions' rules or events.");
        }
    }

    internal static string And(IReadOnlyList<string> items) => items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}

/// <summary>
/// The first time an action of the app changes a direct-edit field (ADR 0019 §4): a warning in the log, once per action and
/// field. Not a health warning: /health stays as it is.
/// </summary>
internal sealed class DirectEditWatch(Func<SemanticModel> model, ILoggerFactory? logs)
{
    private readonly ConcurrentDictionary<string, byte> _said = new(StringComparer.Ordinal);
    private readonly ILogger? _log = logs?.CreateLogger("Vetoable");

    /// <summary>What was said, for tests and diagnostics.</summary>
    public IReadOnlyCollection<string> Said => _said.Keys.ToList();

    public void Saw(ChangeSet cs)
    {
        if (cs.Action.ActionName is UpdateFieldsAction.Name or RevertAction.Name) return;
        var m = model();
        foreach (var c in cs.Diff.Changes)
        foreach (var f in c.Fields)
        {
            if (m.Entity(c.Entity)?.Fields.FirstOrDefault(x => x.Name == f.Field) is not { DirectEdit: true }) continue;
            var key = $"{cs.Action.ActionName}|{c.Entity}.{f.Field}";
            if (_said.TryAdd(key, 0) && _log is not null)
                _log.LogWarning("{Action} changes {Entity}.{Field}, which vetoable.update_fields also edits directly. A direct edit skips {Action}'s rules and events.",
                    cs.Action.ActionName, c.Entity, f.Field, cs.Action.ActionName);
        }
    }
}
