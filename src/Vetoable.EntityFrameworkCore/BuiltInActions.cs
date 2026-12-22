using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Generic field edits as an ordinary action, so they go through dry-run, diff, approval and apply like any other.
/// Only fields marked directEdit (ADR 0019 §4); read-only and hidden fields, keys and read-only entities are refused. App
/// validation runs in SaveChanges. Registered only when the app marks a field.
/// </summary>
internal sealed class BuiltInActions<TContext>(TContext db, SemanticModel model, ChangeSetService vetoable, VetoableExecutionContext exec, RowScopes rowScopes) where TContext : DbContext
{
    public const string UpdateFieldsName = BuiltInActionNames.UpdateFields;

    [AgentAction(UpdateFieldsName, Description = "Change fields of one record. Only fields the model marks as direct edit.")]
    public async Task UpdateFields(
        [Describe("Entity name from the semantic model")] string entity,
        [Describe("Primary key of the record")] string key,
        [Describe("Field name → new value")] Dictionary<string, JsonElement> fields,
        [Describe("Why, in a few words, for the people who approve")] string? reason = null,
        CancellationToken ct = default)
    {
        var semantic = model.Entity(entity) ?? throw new VetoableException($"Unknown entity '{entity}'.");
        // The principal's read right on the entity is part of the action (dry-run and apply, R8, R10), not of one adapter.
        if (exec.ActingAs is { } who && !await vetoable.Permissions.CanReadAsync(who, semantic.Name, ct))
            throw new VetoableException($"Unknown entity '{entity}'.");
        if (semantic.ReadOnly) throw new VetoableForbiddenException($"'{entity}' is read-only for agents.");
        if (fields.Count == 0) throw new VetoableException("No fields to change.");

        var type = EfQuery<TContext>.EntityType(db, semantic.Name);
        var notFound = new VetoableException($"{semantic.Name} {key} was not found."); // one answer: missing, outside the scope, secret key (F6, F11)
        // An agent never addresses a row by a key it may not see, and never reaches a row outside its user's scope -
        // checked before the row is loaded, so "would change nothing" cannot answer for such a row (F6, X16).
        if (exec.ActingAs?.ActingAgent is not null && semantic.Fields.Any(f => f.IsKey && f.Sensitive)) throw notFound;
        object?[] keyValues;
        try { keyValues = RowScopeQueries.ParseKey(type, key); } catch (Exception) { throw notFound; }
        if (exec.ActingAs is { } subject && rowScopes.For(type.ClrType, RowScopes.SubjectOf(subject)) is { } scope
            && !RowScopeQueries.InScope(db, type, keyValues, scope)) throw notFound;
        var record = await db.FindAsync(type.ClrType, keyValues, ct) ?? throw notFound;
        var entry = db.Entry(record);

        foreach (var (name, value) in fields)
        {
            var field = semantic.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                        ?? throw new VetoableForbiddenException($"'{entity}' has no editable field '{name}'.");
            // An agent writing a sensitive value would learn from "nothing changes" whether its guess was right (N6).
            if (field.Sensitive && exec.ActingAs?.ActingAgent is not null)
                throw new VetoableForbiddenException($"'{semantic.Name}.{field.Name}' is sensitive: agents cannot change it.");
            if (field.ReadOnly) throw new VetoableForbiddenException($"'{entity}.{field.Name}' is read-only.");
            if (!field.DirectEdit) // ADR 0019 §4: a direct edit skips the app's rules and events, so only where the app allows it
                throw new VetoableForbiddenException($"'{semantic.Name}.{field.Name}' is not open to direct edits: change it through the app's own action.");
            var property = entry.Property(field.Name);
            property.CurrentValue = EfQuery<TContext>.Convert(value, property.Metadata.ClrType);
        }
        await db.SaveChangesAsync(ct);
    }
}
