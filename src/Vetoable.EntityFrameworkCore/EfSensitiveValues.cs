using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The sensitive values around a change (ADR 0016 §11): the diff's own values of sensitive fields, and the sensitive fields of
/// the rows it touches and of the records they refer to (a Refund's Order, the Order's Customer: two steps), as they are now.
/// "Sensitive" is the semantic model's (attribute or vetoable.json), the same the agent's view masks. When no sensitive field is
/// in reach of the change's rows (by the model alone), it reads nothing: a list of such changes costs no query (ADR 0022).
/// </summary>
internal sealed class EfSensitiveValues<TContext>(IServiceScopeFactory scopes, SemanticModel model) : ISensitiveValues where TContext : DbContext
{
    public const int Depth = 2;

    public async Task<IReadOnlyCollection<string>> OfAsync(ChangeSet cs, CancellationToken ct)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var diff = cs.AppliedDiff ?? cs.Diff;
        foreach (var c in diff.Changes)
            foreach (var f in c.Fields.Where(f => Sensitive(c.Entity).Contains(f.Field)))
            {
                if (f.Before is { } b) found.Add(b);
                if (f.After is { } a) found.Add(a);
            }
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        var seen = new HashSet<(Type, string)>();
        foreach (var c in diff.Changes)
        {
            var type = ctx.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == c.Entity && !t.IsOwned());
            var created = RecordRef.IsNotARecordYet(c); // the diff's mark, not a "+": a real key may start with one
            if (type is null || !InReach(type, created)) continue; // nothing sensitive to find there: no read
            if (!created && await FindAsync(ctx, type, c.Key, ct) is { } row) await VisitAsync(ctx, type, row, 0, found, seen, ct);
            else // a row the change creates: the records its references name, from the diff's values
                foreach (var fk in type.GetForeignKeys().Where(k => k.Properties.Count == 1))
                    if (c.Fields.FirstOrDefault(f => f.Field == fk.Properties[0].Name)is { After: { } key, Ref: null }
                        && await FindAsync(ctx, fk.PrincipalEntityType, key, ct) is { } principal)
                        await VisitAsync(ctx, fk.PrincipalEntityType, principal, 1, found, seen, ct);
        }
        return found;
    }

    private async Task VisitAsync(DbContext ctx, IEntityType type, object row, int depth, HashSet<string> found, HashSet<(Type, string)> seen, CancellationToken ct)
    {
        var entry = ctx.Entry(row);
        var key = string.Join("|", type.FindPrimaryKey()!.Properties.Select(p => entry.Property(p.Name).CurrentValue));
        if (!seen.Add((type.ClrType, key))) return;
        var sensitive = Sensitive(type.ClrType.Name);
        foreach (var p in entry.Properties.Where(p => sensitive.Contains(p.Metadata.Name)))
            if (DiffCapture.Text(p.Metadata, p.CurrentValue) is { } v) found.Add(v);
        foreach (var path in sensitive.Where(NestedFields.IsNestedPath)) // a sensitive field of an owned or complex type (ADR 0027)
            if (NestedFields.PropertyAt(entry, path) is { } nested && DiffCapture.Text(nested.Metadata, nested.CurrentValue) is { } text) found.Add(text);
        if (depth >= Depth) return;
        foreach (var fk in type.GetForeignKeys().Where(k => k.Properties.Count == 1))
            if (entry.Property(fk.Properties[0].Name).CurrentValue is { } value
                && await ctx.FindAsync(fk.PrincipalEntityType.ClrType, [value], ct) is { } principal)
                await VisitAsync(ctx, fk.PrincipalEntityType, principal, depth + 1, found, seen, ct);
    }

    private static async Task<object?> FindAsync(DbContext ctx, IEntityType type, string key, CancellationToken ct)
    {
        try { return await ctx.FindAsync(type.ClrType, RowScopeQueries.ParseKey(type, key), ct); }
        catch (Exception ex) when (RowScopeQueries.NotAKey(ex)) { return null; } // like missing (F11)
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(IEntityType, int), bool> _reach = new();

    /// <summary>
    /// A sensitive field on a row read at this depth or on a record it refers to, within <see cref="Depth"/> steps - what
    /// <see cref="VisitAsync"/> would read. An added row is not read itself: its walk starts at the records it names (depth 1).
    /// </summary>
    private bool InReach(IEntityType type, bool added) =>
        added ? Principals(type).Any(p => Has(p, 1)) : Has(type, 0);

    private bool Has(IEntityType type, int depth) => _reach.GetOrAdd((type, depth), key =>
        Sensitive(key.Item1.ClrType.Name).Count > 0 || key.Item2 < Depth && Principals(key.Item1).Any(p => Has(p, key.Item2 + 1)));

    private static IEnumerable<IEntityType> Principals(IEntityType type) =>
        type.GetForeignKeys().Where(k => k.Properties.Count == 1).Select(k => k.PrincipalEntityType);

    private HashSet<string> Sensitive(string entity) =>
        model.Entity(entity)?.Fields.Where(f => f.Sensitive).Select(f => f.Name).ToHashSet(StringComparer.Ordinal) ?? [];
}
