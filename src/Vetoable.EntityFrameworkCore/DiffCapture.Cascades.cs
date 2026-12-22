using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>A delete the database would cascade to rows the diff does not show is refused (N2).</summary>
internal sealed partial class DiffCapture
{
    /// <summary>
    /// Checked by fact (N2): for every foreign key that points at a deleted row with a database-side Cascade or SetNull - with or
    /// without a navigation, many-to-many join rows included - every dependent in the database (ignoring query filters) must be
    /// deleted by the action, or have its foreign key written to another value, so it is in the diff. The dependents are read
    /// from the database, never from EF's memory (a stub may carry a stale foreign key: final reviews 6 and 7, F3-fake, F3-mod):
    /// one query per foreign key and SaveChanges, whatever the number of deleted rows (final review 7).
    /// </summary>
    private void RequireVisibleCascades(IReadOnlyList<EntityEntry> deleted)
    {
        if (deleted.Count == 0) return;
        var byForeignKey = deleted
            .SelectMany(principal => principal.Metadata.GetAllBaseTypesInclusive().SelectMany(t => t.GetReferencingForeignKeys())
                .Where(fk => fk.DeleteBehavior is DeleteBehavior.Cascade or DeleteBehavior.SetNull)
                .Where(fk => !fk.IsOwnership) // owned columns live in the owner's row (OwnsMany is refused at startup)
                .Distinct()
                .Select(fk => (Fk: fk, Principal: principal)))
            .GroupBy(x => x.Fk);

        foreach (var group in byForeignKey)
        {
            var fk = group.Key;
            var principals = new Dictionary<string, EntityEntry>(StringComparer.Ordinal);
            foreach (var (_, principal) in group)
            {
                var key = fk.PrincipalKey.Properties.Select(p => principal.Property(p.Name).OriginalValue).ToArray();
                if (key.Any(k => k is null)) continue;
                principals.TryAdd(Text(fk.PrincipalKey.Properties, key), principal);
            }
            if (principals.Count == 0) continue;

            var keys = principals.Values.Select(e => fk.PrincipalKey.Properties.Select(p => e.Property(p.Name).OriginalValue).ToArray()).ToList();
            var dependentKey = fk.DeclaringEntityType.FindPrimaryKey()!.Properties;
            var tracked = _ctx!.ChangeTracker.Entries()
                .Where(e => fk.DeclaringEntityType.IsAssignableFrom(e.Metadata) && e.State is EntityState.Deleted or EntityState.Modified)
                .GroupBy(e => KeyOf(e, current: false))
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            foreach (var (rowKey, rowForeignKey) in DependentsInDatabase(fk, keys))
            {
                var handled = tracked.TryGetValue(Text(dependentKey, rowKey), out var e)
                              && (e.State == EntityState.Deleted
                                  || fk.Properties.Any(p => e.Property(p.Name).IsModified) // the foreign key is written ...
                                  && Text(fk.Properties, fk.Properties.Select(p => e.Property(p.Name).CurrentValue).ToArray())
                                  != Text(fk.Properties, rowForeignKey)); // ... to another row
                if (handled) continue;
                var name = principals.TryGetValue(Text(fk.Properties, rowForeignKey), out var parent) ? Name(parent) : Name(principals.Values.First());
                throw new VetoablePeopleOnlyException(
                    $"Deleting {name} would change related rows the change does not show. Load them in the action so they are part of the change.");
            }
        }
    }

    private static string Text(IReadOnlyList<IProperty> props, object?[] values) =>
        RecordKey.Join(props.Select((p, i) => Format(Provider(p, values[i]))).ToList());

    /// <summary>The key and foreign key of every row in the database that points at one of <paramref name="keys"/>: one query per chunk.</summary>
    private IEnumerable<(object?[] Key, object?[] ForeignKey)> DependentsInDatabase(IForeignKey fk, List<object?[]> keys)
    {
        var type = fk.DeclaringEntityType;
        var clr = type.ClrType;
        var pk = type.FindPrimaryKey()!.Properties;
        var set = type.HasSharedClrType
            ? typeof(DbContext).GetMethod(nameof(DbContext.Set), [typeof(string)])!.MakeGenericMethod(clr).Invoke(_ctx, [type.Name])!
            : typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(clr).Invoke(_ctx, null)!;
        var all = (IQueryable)typeof(EntityFrameworkQueryableExtensions).GetMethod(nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
                [typeof(IQueryable<>).MakeGenericType(Type.MakeGenericMethodParameter(0))])!
            .MakeGenericMethod(clr).Invoke(null, [set])!;
        var whereMethod = typeof(Queryable).GetMethods()
            .First(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(clr);
        var selectMethod = typeof(Queryable).GetMethods()
            .First(m => m.Name == nameof(Queryable.Select) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(clr, typeof(object[]));

        var x = Expression.Parameter(clr, "x");
        Expression Column(IProperty p) => Expression.Call(typeof(EF), nameof(EF.Property), [p.ClrType], x, Expression.Constant(p.Name));
        var columns = pk.Concat(fk.Properties).ToList();
        var projection = Expression.Lambda(Expression.NewArrayInit(typeof(object), columns.Select(p => Expression.Convert(Column(p), typeof(object)))), x);

        const int chunk = 100;
        for (var from = 0; from < keys.Count; from += chunk)
        {
            Expression? any = null;
            foreach (var key in keys.Skip(from).Take(chunk))
            {
                Expression? all2 = null;
                for (var i = 0; i < fk.Properties.Count; i++)
                {
                    var p = fk.Properties[i];
                    var eq = Expression.Equal(Column(p), Expression.Constant(key[i], p.ClrType));
                    all2 = all2 is null ? eq : Expression.AndAlso(all2, eq);
                }
                any = any is null ? all2 : Expression.OrElse(any, all2!);
            }
            var q = (IQueryable)whereMethod.Invoke(null, [all, Expression.Lambda(any!, x)])!;
            q = (IQueryable)selectMethod.Invoke(null, [q, projection])!;
            foreach (object?[] row in q)
                yield return (row[..pk.Count], row[pk.Count..]);
        }
    }
}
