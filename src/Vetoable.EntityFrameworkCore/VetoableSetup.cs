using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>One thing said about an entity or a field, and where it was said ("attribute", "vetoable.json", "default").</summary>
internal sealed record SetupMark(string What, string Source)
{
    public const string Hidden = "hidden", ReadOnly = "read-only", Sensitive = "sensitive", DirectEdit = "direct-edit", Stamped = "stamped", Technical = "technical";
    public const string Attribute = "attribute", Json = "vetoable.json", Default = "default";

    /// <summary>More words for the mark: the kind of a stamp ("time"), why a table was hidden.</summary>
    public string? Detail { get; init; }
}

internal sealed record SetupField(string Name, IReadOnlyList<SetupMark> Marks);

/// <param name="Package">The entity is a package's own (its table is <c>&lt;id&gt;_Name</c>): only its technical marks are listed.</param>
internal sealed record SetupEntity(string Name, RowScopeKind RowScope, string? RowScopeParent, IReadOnlyList<SetupMark> Marks, IReadOnlyList<SetupField> Fields, bool Package = false)
{
    /// <summary>An entity without a class of its own that links two records (it has foreign keys): its rows are judged by both ends whatever is declared for it.</summary>
    public bool JoinTable { get; init; }
}

/// <summary>
/// What <c>AddVetoable</c> was told, kept for reading only (the settings page, ADR 0030 §6): which vetoable.json was loaded, and per
/// entity the row rule and what is declared about it and its fields, each with where it was said. Built once from the EF model, the
/// attributes and vetoable.json. It decides nothing: the semantic model, the row scopes and the stamped columns do; a test checks
/// that this says the same as they do.
/// </summary>
internal sealed class VetoableSetup(VetoableBuilder builder, string? jsonPath, Func<IReadOnlyList<SetupEntity>> entities)
{
    private readonly Lazy<IReadOnlyList<SetupEntity>> _entities = new(entities);

    /// <summary>"none", "code" (given in code) or "file".</summary>
    public string JsonSource => builder.Json is null ? "none" : jsonPath is null ? "code" : "file";
    /// <summary>The loaded file's name, without where it lies on this machine (that is in the startup log).</summary>
    public string? JsonFileName => jsonPath is null ? null : Path.GetFileName(jsonPath);
    public VetoableJson? Json => builder.Json;

    /// <summary>The options as the app set them in code; the registered <see cref="VetoableOptions"/> adds the host's environment.</summary>
    public IReadOnlyList<SetupEntity> Entities => _entities.Value;

    internal static IReadOnlyList<SetupEntity> Read(IModel model, VetoableJson? json, RowScopes scopes, StampedColumns stamped)
    {
        var result = new List<SetupEntity>();
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType).OrderBy(t => t.ClrType.Name, StringComparer.Ordinal))
        {
            if (VetoableModelBuilderExtensions.IsVetoableEntity(t))
            {
                if (PackageEntity(t) is { } own) result.Add(own);
                continue;
            }
            var name = t.ClrType.Name;
            var j = json?.Entity(name);
            var marks = new List<SetupMark>();
            if (Said(t.ClrType.GetCustomAttribute<AgentHiddenAttribute>() is not null, j?.Hidden) is { } hidden) marks.Add(new(SetupMark.Hidden, hidden));
            else if (j?.Hidden != false && LogTables.Why(t) is { } why) marks.Add(new(SetupMark.Hidden, SetupMark.Default) { Detail = why });
            if (Said(t.ClrType.GetCustomAttribute<AgentReadOnlyAttribute>() is not null, j?.ReadOnly) is { } readOnly) marks.Add(new(SetupMark.ReadOnly, readOnly));

            var fields = new List<SetupField>();
            var stamps = stamped.Of(name);
            foreach (var f in NestedFields.Of(t).Where(f => !f.Property.IsShadowProperty()).OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                var jf = json?.Field(name, f.Path);
                var said = new List<SetupMark>();
                if (Said(f.Info?.GetCustomAttribute<AgentHiddenAttribute>() is not null, jf?.Hidden) is { } h) said.Add(new(SetupMark.Hidden, h));
                if (Said(f.Info?.GetCustomAttribute<AgentReadOnlyAttribute>() is not null, jf?.ReadOnly) is { } r) said.Add(new(SetupMark.ReadOnly, r));
                if (Said(f.Info?.GetCustomAttribute<SensitiveAttribute>() is not null, jf?.Sensitive) is { } s) said.Add(new(SetupMark.Sensitive, s));
                if (!NestedFields.IsNestedPath(f.Path) && Said(f.Info?.GetCustomAttribute<DirectEditAttribute>() is not null, jf?.DirectEdit) is { } d) said.Add(new(SetupMark.DirectEdit, d));
                if (stamps is not null && stamps.TryGetValue(f.Path, out var kind))
                    said.Add(new(SetupMark.Stamped, f.Info?.GetCustomAttribute<StampedAttribute>() is not null ? SetupMark.Attribute : SetupMark.Json) { Detail = kind.ToString().ToLowerInvariant() });
                if (said.Count > 0) fields.Add(new(f.Path, said));
            }
            var (scope, parent) = scopes.Declared(t.ClrType);
            result.Add(new SetupEntity(name, scope, parent?.Name, marks, fields));
        }
        // An entity without a class of its own (a join table, a property bag) is listed when a scope is declared for it by name: it is
        // a rule the app set, and it must not read as "none".
        foreach (var t in model.GetEntityTypes().Where(t => t.HasSharedClrType && !t.IsOwned() && scopes.DeclaredFor(t.Name) != RowScopeKind.None).OrderBy(t => t.Name, StringComparer.Ordinal))
            result.Add(new SetupEntity(t.Name, scopes.DeclaredFor(t.Name), null, [], []) { JoinTable = t.GetForeignKeys().Any() });
        return result;
    }

    /// <summary>Where a flag was said: the attribute, else vetoable.json's true; null when neither says it.</summary>
    private static string? Said(bool attribute, bool? json) => attribute ? SetupMark.Attribute : json == true ? SetupMark.Json : null;

    /// <summary>A package's own entity with the fields it marked [Technical] (ADR 0026 point 21); null for the core's tables and for a package entity that marks nothing.</summary>
    private static SetupEntity? PackageEntity(IEntityType t)
    {
        if (VetoableModelBuilderExtensions.IsVetoableEntity(t.ClrType)) return null;
        var marks = t.ClrType.GetCustomAttribute<TechnicalAttribute>() is not null ? new List<SetupMark> { new(SetupMark.Technical, SetupMark.Attribute) } : [];
        var fields = t.ClrType.GetProperties(BindingFlags.Instance | BindingFlags.Public).Where(p => p.GetCustomAttribute<TechnicalAttribute>() is not null)
            .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new SetupField(p.Name, [new(SetupMark.Technical, SetupMark.Attribute)])).ToList();
        return marks.Count == 0 && fields.Count == 0 ? null : new SetupEntity(t.ClrType.Name, RowScopeKind.None, null, marks, fields, Package: true);
    }
}
