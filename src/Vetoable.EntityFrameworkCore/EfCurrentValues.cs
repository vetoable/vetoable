using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// A row as it is now, each scalar value formatted exactly as the diff formats it (the provider value, DiffCapture.Format),
/// so "now differs from before" is a plain comparison (ADR 0016 §5).
/// </summary>
internal sealed class EfCurrentValues<TContext>(IServiceScopeFactory scopes) : ICurrentValues where TContext : DbContext
{
    public async Task<IReadOnlyDictionary<string, string?>?> ReadAsync(RecordRef record, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        var type = ctx.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == record.Entity && !t.IsOwned() && !t.HasSharedClrType);
        if (type is null) return null;
        object?[] key;
        try { key = RowScopeQueries.ParseKey(type, record.Key); }
        catch (Exception ex) when (RowScopeQueries.NotAKey(ex)) { return null; } // like missing (F11)
        var row = await ctx.FindAsync(type.ClrType, key, ct); // any key, composite included
        if (row is null) return null;
        var entry = ctx.Entry(row);
        var values = entry.Properties.ToDictionary(p => p.Metadata.Name, p => DiffCapture.Text(p.Metadata, p.CurrentValue), StringComparer.Ordinal);
        foreach (var f in NestedFields.Of(type).Where(f => NestedFields.IsNestedPath(f.Path))) // owned and complex parts, by path (ADR 0027)
            values[f.Path] = NestedFields.PropertyAt(entry, f.Path) is { } p ? DiffCapture.Text(f.Property, p.CurrentValue) : null;
        return values;
    }
}
