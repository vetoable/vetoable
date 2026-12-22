using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Builds the semantic model from EF Core metadata (entities, keys, fields, constraints, relationships)
/// plus Vetoable attributes, and from the registered [AgentAction] methods.
/// </summary>
internal static class SemanticModelBuilder
{
    public static SemanticModel Build(IModel efModel, ActionRegistry actions, VetoableJson? json = null) => Build(efModel, actions, json, null, (StampedColumns?)null);

    /// <param name="autoHidden">Receives the entities hidden as the app's event log or outbox, with why (ADR 0019 §6).</param>
    public static SemanticModel Build(IModel efModel, ActionRegistry actions, VetoableJson? json, ICollection<string>? autoHidden) => Build(efModel, actions, json, autoHidden, null);

    internal static SemanticModel Build(IModel efModel, ActionRegistry actions, VetoableJson? json, ICollection<string>? autoHidden, StampedColumns? stamped)
    {
        var candidates = efModel.GetEntityTypes()
            .Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t)).ToList();
        // A name in vetoable.json that the model does not have is a typo: said at startup, not ignored (ADR 0011 §4).
        foreach (var (name, e) in json?.Entities ?? [])
        {
            var type = candidates.FirstOrDefault(t => t.ClrType.Name == name)
                       ?? throw new InvalidOperationException($"vetoable.json names entity '{name}', which the model does not have.");
            var known = NestedFields.Of(type).Where(f => !f.Property.IsShadowProperty()).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var (field, f) in e.Fields)
            {
                if (!known.Contains(field))
                    throw new InvalidOperationException($"vetoable.json names field '{name}.{field}', which the entity does not have"
                        + (field.Contains('.') ? " (a field of an owned or complex type is named by its path, like ShipToAddress.Street; collections and JSON columns are not shown)." : "."));
                if (field.Contains('.') && f.DirectEdit == true)
                    throw new InvalidOperationException($"{name}.{field} is marked directEdit, but it is a part of another type: direct edits change the entity's own fields.");
            }
        }
        var entities = candidates
            .Where(t => !Hidden(t, json, autoHidden))
            .Select(t => BuildEntity(t, json, stamped))
            .ToList();
        DirectEdits.RequireEditable(candidates, entities, json); // ADR 0019 §4

        var semanticActions = actions.Actions.Where(a => a.PackageId is null).Select(a => new SemanticAction(
            a.Name,
            a.Attribute.Description ?? XmlDocs.Of(a.Method),
            a.Attribute.Category,
            actions.ApprovalsOf(a.Name),
            a.Method.GetParameters()
                .Where(p => p.ParameterType != typeof(CancellationToken))
                .Select(p =>
                {
                    var j = json?.Actions.GetValueOrDefault(a.Name)?.Arguments.GetValueOrDefault(p.Name!);
                    var (money, currency) = VetoableJson.Money($"Action '{a.Name}' argument '{p.Name}'", p.GetCustomAttribute<MoneyAttribute>(), j?.Type, j?.Currency);
                    return new SemanticParameter(p.Name!, Map(p.ParameterType).Type,
                        p.GetCustomAttribute<DescribeAttribute>()?.Text ?? XmlDocs.Of(p), !p.HasDefaultValue && IsRequired(p), money, currency);
                })
                .ToList(),
            a.SignatureHash));

        return SemanticModelText.Create(entities, semanticActions);
    }

    /// <summary>[AgentHidden] or "hidden" (said differently in both: startup stops); else the app's log tables unless "hidden": false.</summary>
    private static bool Hidden(IEntityType t, VetoableJson? json, ICollection<string>? autoHidden)
    {
        var said = json?.Entity(t.ClrType.Name)?.Hidden;
        if (VetoableJson.Flag($"Entity '{t.ClrType.Name}' hidden", t.ClrType.GetCustomAttribute<AgentHiddenAttribute>() is not null, said)) return true;
        if (said == false || LogTables.Why(t) is not { } why) return false;
        autoHidden?.Add($"{t.ClrType.Name} ({why})");
        return true;
    }

    private static SemanticEntity BuildEntity(IEntityType t, VetoableJson? json, StampedColumns? stamped)
    {
        var name = t.ClrType.Name;
        var entityReadOnly = VetoableJson.Flag($"Entity '{name}' read-only", t.ClrType.GetCustomAttribute<AgentReadOnlyAttribute>() is not null, json?.Entity(name)?.ReadOnly);
        var keyProps = t.FindPrimaryKey()?.Properties.Select(p => p.Name).ToHashSet() ?? [];

        // Fields of owned and complex types are fields of the root, by path ("ShipToAddress.Street"); the attributes are those of the
        // property in the owned class, so [Sensitive] on Address.Street covers every owner (ADR 0027 §1).
        var fields = NestedFields.Of(t)
            .Where(f => !f.Property.IsShadowProperty() && !DiffCapture.IsOpaque(f.Property)) // a value Vetoable cannot show is not the agents' (ADR 0019 §1)
            .Where(f => !VetoableJson.Flag($"Field '{name}.{f.Path}' hidden", f.Info?.GetCustomAttribute<AgentHiddenAttribute>() is not null, json?.Field(name, f.Path)?.Hidden))
            .Select(f =>
            {
                var (type, enumValues) = Map(f.Property.ClrType);
                var j = json?.Field(name, f.Path);
                var nested = NestedFields.IsNestedPath(f.Path);
                var money = VetoableJson.Money($"Field '{name}.{f.Path}'", f.Info?.GetCustomAttribute<MoneyAttribute>(), j?.Type, j?.Currency);
                return new SemanticField(
                    f.Path, type,
                    VetoableJson.Merge($"Field '{name}.{f.Path}' description", f.Info?.GetCustomAttribute<DescribeAttribute>()?.Text, j?.Description)
                        ?? (f.Info is null ? null : XmlDocs.Of(f.Info)),
                    Required: !nested && !f.Property.IsNullable,
                    IsKey: !nested && keyProps.Contains(f.Path),
                    ReadOnly: entityReadOnly || !nested && keyProps.Contains(f.Path)
                              || VetoableJson.Flag($"Field '{name}.{f.Path}' read-only", f.Info?.GetCustomAttribute<AgentReadOnlyAttribute>() is not null, j?.ReadOnly),
                    Sensitive: VetoableJson.Flag($"Field '{name}.{f.Path}' sensitive", f.Info?.GetCustomAttribute<SensitiveAttribute>() is not null, j?.Sensitive),
                    MaxLength: f.Property.GetMaxLength(),
                    EnumValues: enumValues,
                    Money: money.Money, Currency: money.Currency,
                    DirectEdit: !nested && DirectEdits.Marked(name, f.Property, json),
                    Stamped: stamped?.Of(name) is { } st && st.TryGetValue(f.Path, out var sk) ? sk : null); // a changed declaration changes the model hash (ADR 0028 §8)
            })
            .ToList();

        // Relationships to [AgentHidden] entities stay in the model: the secret-key rule masks FKs to them (V1); AgentView drops
        // relationships to entities the principal cannot see from what an agent reads.
        var relationships = t.GetNavigations()
            .Where(n => !VetoableModelBuilderExtensions.IsVetoableEntity(n.TargetEntityType))
            .Select(n => new SemanticRelationship(
                n.Name,
                n.TargetEntityType.ClrType.Name,
                n.IsCollection ? RelationshipKind.Many : RelationshipKind.One,
                n.ForeignKey.Properties.Select(p => p.Name).ToList()))
            // Foreign keys without a navigation are relationships too: the secret-key rule must see them (X14, X15).
            .Concat(t.GetForeignKeys()
                .Where(fk => fk.DependentToPrincipal is null && !fk.IsOwnership
                             && !VetoableModelBuilderExtensions.IsVetoableEntity(fk.PrincipalEntityType))
                .Select(fk => new SemanticRelationship(
                    string.Join("_", fk.Properties.Select(p => p.Name)),
                    fk.PrincipalEntityType.ClrType.Name, RelationshipKind.One, fk.Properties.Select(p => p.Name).ToList())))
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        return new SemanticEntity(t.ClrType.Name,
            VetoableJson.Merge($"Entity '{name}' description", t.ClrType.GetCustomAttribute<DescribeAttribute>()?.Text, json?.Entity(name)?.Description) ?? XmlDocs.Of(t.ClrType),
            entityReadOnly, fields, relationships, DisplayFields.Resolve(t, json)?.Name); // ADR 0019 §7
    }

    /// <summary>Value types: not Nullable&lt;T&gt;. Reference types: declared non-nullable (C# nullable annotations).</summary>
    private static bool IsRequired(ParameterInfo p) =>
        p.ParameterType.IsValueType
            ? Nullable.GetUnderlyingType(p.ParameterType) is null
            : new NullabilityInfoContext().Create(p).WriteState == NullabilityState.NotNull;

    private static (SemanticType Type, IReadOnlyList<string>? EnumValues) Map(Type clr)
    {
        var t = Nullable.GetUnderlyingType(clr) ?? clr;
        if (t.IsEnum) return (SemanticType.Enum, Enum.GetNames(t));
        return t switch
        {
            _ when t == typeof(string) || t == typeof(char) => (SemanticType.String, null),
            _ when t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) => (SemanticType.Integer, null),
            _ when t == typeof(decimal) || t == typeof(double) || t == typeof(float) => (SemanticType.Decimal, null),
            _ when t == typeof(bool) => (SemanticType.Boolean, null),
            _ when t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly) => (SemanticType.DateTime, null),
            _ when t == typeof(Guid) => (SemanticType.Guid, null),
            _ => (SemanticType.Other, null),
        };
    }
}
