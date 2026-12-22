using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// What the app declared read-only for assistants (ADR 0033), by the name a change carries: read from the app's model and
/// vetoable.json, not from what an assistant is shown, so an entity that is hidden as well is still protected.
/// </summary>
internal static class ReadOnlyEntities
{
    public static IReadOnlyDictionary<string, ReadOnlyDeclaration> Build(IModel model, VetoableJson? json)
    {
        // The class itself or one it derives from: a row of a derived class is a row of the read-only entity.
        IEntityType? Declared(IEntityType type)
        {
            for (var t = type; t is not null; t = t.BaseType)
                if (!t.HasSharedClrType && (t.ClrType.GetCustomAttribute<AgentReadOnlyAttribute>() is not null || json?.Entity(t.ClrType.Name)?.ReadOnly == true))
                    return t;
            return null;
        }
        var map = new Dictionary<string, ReadOnlyDeclaration>(StringComparer.Ordinal);
        // An owned type is not here: its fields are part of its owner's row and are changed under the owner's name (ADR 0027).
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !VetoableModelBuilderExtensions.IsVetoableEntity(t)))
        {
            if (!t.HasSharedClrType) { if (Declared(t) is { } own) map[t.ClrType.Name] = new(own.ClrType.Name, t.ClrType.Name, Link: false, [own.ClrType.Name, t.ClrType.Name]); }
            // A table without a class of its own that links entities (a many-to-many join): adding or removing a row changes what
            // each of its ends is linked to.
            else if (t.GetForeignKeys().Select(fk => Declared(fk.PrincipalEntityType)).FirstOrDefault(end => end is not null) is { } end)
                map[t.Name] = new(end.ClrType.Name, t.Name, Link: true, t.GetForeignKeys().Select(fk => fk.PrincipalEntityType.ClrType.Name).Distinct().ToList()); // every end: the table's name tells them
        }
        return map;
    }
}
