using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Rows of many-to-many join tables under a row scope (ADR 0006).</summary>
internal sealed partial class EfRowScopeCheck<TContext>
{

    /// <summary>
    /// A row of a many-to-many join table. No scope can be declared on it, so it is seen exactly when the row at each end of it is:
    /// a tag added to an order outside the person's scope is outside it too. An end that this same change creates ("+n") is a row
    /// of the diff and is judged there. A key that cannot be read back leaves the row hidden (fail closed).
    /// </summary>
    private static DbContext ctx0(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<TContext>();

    /// <summary>The stored values of a join row by its key, as the diff writes them; null when there is no such row or the key is not one.</summary>
    private static async Task<IReadOnlyDictionary<string, string?>?> ReadStoredAsync(DbContext ctx, IEntityType join, string key, CancellationToken ct)
    {
        object?[] keys;
        try { keys = RowScopeQueries.ParseKey(join, key); }
        catch (Exception ex) when (RowScopeQueries.NotAKey(ex)) { return null; }
        var row = join.HasSharedClrType ? await ctx.Set<Dictionary<string, object>>(join.Name).FindAsync(keys, ct) : await ctx.FindAsync(join.ClrType, keys, ct);
        if (row is null) return null;
        return ctx.Entry(row).Properties.ToDictionary(p => p.Metadata.Name, p => DiffCapture.Text(p.Metadata, p.CurrentValue), StringComparer.Ordinal);
    }

    private async Task<bool> JoinRowVisibleAsync(Principal person, string entity, string key, EntityChange? change, CancellationToken ct)
    {
        var ends = new List<RecordRef>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            if (Resolve(scope.ServiceProvider.GetRequiredService<TContext>(), entity) is not { } join) return false;
            var pk = join.FindPrimaryKey()?.Properties.ToList() ?? [];
            IReadOnlyList<string> parts;
            try { parts = RecordKey.Split(key, pk.Count); }
            catch (FormatException) { return false; }
            if (!join.GetForeignKeys().Any()) return false;
            IReadOnlyDictionary<string, string?>? stored = null;
            var storedRead = false;
            foreach (var fk in join.GetForeignKeys())
            {
                // The end the row points at (or will), and the end it pointed at before: the same row unless the change re-points the foreign key.
                var (now, was) = (new List<string?>(), new List<string?>());
                foreach (var property in fk.Properties)
                {
                    var at = pk.IndexOf(property);
                    var field = change?.Fields.FirstOrDefault(f => f.Field == property.Name);
                    var (after, before) = at >= 0 ? (parts[at], parts[at]) : (field?.After ?? field?.Before, field?.Before ?? field?.After);
                    // A foreign key that is in neither the key nor the changed fields (a join row with a payload, changed in the payload only): the end is read
                    // from the stored row. A row that cannot be read leaves it hidden, as before.
                    if (after is null && at < 0)
                    {
                        if (!storedRead) (stored, storedRead) = (await ReadStoredAsync(ctx0(scope), join, key, ct), true);
                        after = before = stored?.GetValueOrDefault(property.Name);
                    }
                    if (after is not { Length: > 0 } || before is not { Length: > 0 }) return false;
                    now.Add(after);
                    was.Add(before);
                }
                var end = fk.PrincipalEntityType;
                var name = end.HasSharedClrType ? end.Name : end.ClrType.Name;
                // An end this same change creates is named by a reference the diff marks (Ref), never by how its key looks: a real key may start with "+" (a phone number).
                if (change is null || !fk.Properties.Any(p => change.Fields.FirstOrDefault(f => f.Field == p.Name)?.Ref is not null))
                    ends.Add(new RecordRef(name, RecordKey.Join(now)));
                // A re-pointed row left a row behind: whoever may not see that one learns its key from the change, so the old end counts like the new.
                if (!was.SequenceEqual(now)) ends.Add(new RecordRef(name, RecordKey.Join(was)));
            }
        }
        foreach (var end in ends)
            if (!await CanSeeRowAsync(person, end, ct)) return false;
        return true;
    }
}
