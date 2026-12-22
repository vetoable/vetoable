using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Which entities a package owns: the entities the package mapped (tables named <c>&lt;id&gt;_Name</c>, hidden from agents) whose package has
/// actions, with the named rights of those actions and the words the package gave them ([Label], [Technical]). Built once from the model, on first use.
/// </summary>
internal sealed class PackageEntityMap<TContext>(IServiceScopeFactory scopes, ActionRegistry registry) : IPackageEntityMap where TContext : DbContext
{
    private sealed record Owned(string PackageId, IReadOnlyList<string> Rights, PackageEntityWords? Words);

    private readonly Lazy<Dictionary<string, Owned>> _map = new(() => Build(scopes, registry));

    public IReadOnlyList<string>? RightsOf(string entity) => _map.Value.GetValueOrDefault(entity)?.Rights;

    public PackageEntityWords? WordsOf(string entity) => _map.Value.GetValueOrDefault(entity)?.Words;

    public (string Right, string? Resource)? RightWithin(string entity, ActionCall action)
    {
        if (_map.Value.GetValueOrDefault(entity) is not { } owner || registry.Find(action.ActionName) is not { PackageId: { } id, Right: { } right } || id != owner.PackageId) return null;
        return (right, registry.ResourceOf(action));
    }

    private static Dictionary<string, Owned> Build(IServiceScopeFactory scopes, ActionRegistry registry)
    {
        var rights = registry.Actions.Where(a => a.PackageId is not null && a.Right is not null).GroupBy(a => a.PackageId!)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(a => a.Right!).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var map = new Dictionary<string, Owned>(StringComparer.Ordinal);
        if (rights.Count == 0) return map;
        using var scope = scopes.CreateScope();
        foreach (var type in scope.ServiceProvider.GetRequiredService<TContext>().Model.GetEntityTypes())
        {
            if (type.FindAnnotation(VetoableModelBuilderExtensions.InternalAnnotation) is null || type.GetTableName() is not { } table) continue;
            var at = table.IndexOf('_');
            if (at <= 0 || !rights.TryGetValue(table[..at], out var own)) continue;
            var owned = new Owned(table[..at], own, WordsOf(type.ClrType));
            map[type.ClrType.Name] = owned;
            map[type.DisplayName()] = owned;
        }
        return map;
    }

    /// <summary>[Label] on the class and the properties, [Technical] on the properties (ADR 0026 point 21); null when the package says nothing.</summary>
    private static PackageEntityWords? WordsOf(Type clr)
    {
        var label = clr.GetCustomAttribute<LabelAttribute>()?.Text;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var technical = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in clr.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (p.GetCustomAttribute<LabelAttribute>() is { } l) fields[p.Name] = l.Text;
            if (p.GetCustomAttribute<TechnicalAttribute>() is not null) technical.Add(p.Name);
        }
        var entity = clr.GetCustomAttribute<TechnicalAttribute>() is not null;
        return label is null && fields.Count == 0 && technical.Count == 0 && !entity ? null : new PackageEntityWords(label, fields, technical, entity);
    }
}
