using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// ADR 0009 §2: a revert runs the action's declared compensation with the original arguments; without one, a change that sent
/// effects cannot be taken back by the database; otherwise the built-in revert inverts the applied diff.
/// </summary>
internal sealed class RevertPlanner(ActionRegistry registry, Func<IModel>? model = null) : IRevertPlanner
{
    private IModel? _model;

    public ActionCall Plan(ChangeSet original)
    {
        if (registry.UndoOf(original.Action.ActionName) is { } undo)
            return registry.CallJson(undo, original.Action.ArgumentsJson);
        if (CannotTakeBack(original) is { } code) // people's words; for developers: declare Undo on the action (ADR 0009 §2)
            throw new VetoableException(TakeBackCodes.Text(code, Sent(original)));
        return registry.Call(BuiltInActionNames.Revert, new { changeSetId = original.Id });
    }

    /// <summary>Without a declared undo, a change that sent messages cannot be taken back by the database (ADR 0009 §2).</summary>
    public string? CannotTakeBack(ChangeSet original)
    {
        if (registry.UndoOf(original.Action.ActionName) is not null) return null; // the action's own undo decides
        if (Sent(original).Any()) return TakeBackCodes.MessagesSent;
        // What the built-in take-back would refuse when it runs, known from the model alone: said before anyone clicks (ADR 0016 §18).
        if (model is null) return null;
        foreach (var change in (original.AppliedDiff ?? original.Diff).Changes)
            if (RevertRules.Refusal(_model ??= model(), change) is { } code) return code;
        return null;
    }

    private static IEnumerable<string> Sent(ChangeSet original) => (original.AppliedDiff ?? original.Diff).Effects.Select(e => e.Kind).Where(k => k != "trigger");
}

/// <summary>What the built-in take-back cannot do for a row, by the model alone: one place, asked by the card before a click and by the run itself.</summary>
internal static class RevertRules
{
    public static IEntityType? TypeOf(IModel model, EntityChange change) =>
        model.GetEntityTypes().FirstOrDefault(t => !t.HasSharedClrType && t.ClrType.Name == change.Entity);

    public static string? Refusal(IModel model, EntityChange change)
    {
        if (TypeOf(model, change) is not { } type)
            return model.GetEntityTypes().Any(t => t.HasSharedClrType && t.Name == change.Entity && t.GetForeignKeys().Any()) ? TakeBackCodes.LinkTable : TakeBackCodes.ByHand; // a property bag links nothing
        if (type.IsOwned()) return TakeBackCodes.ByHand;
        if (change.Kind != ChangeKind.Deleted) return null;
        if (GeneratedKey(type)) return TakeBackCodes.DatabaseKey;
        return OwnedParts(type) ? TakeBackCodes.OwnedParts : null;
    }

    public static bool GeneratedKey(IEntityType type) => type.FindPrimaryKey()!.Properties.Any(p => p.ValueGenerated != ValueGenerated.Never);
    public static bool OwnedParts(IEntityType type) => type.GetNavigations().Any(n => n.TargetEntityType.IsOwned() && !NestedFields.IsNested(n.TargetEntityType));
}

/// <summary>The inverse of an applied diff, newest row first (ADR 0009 §2, T8.1).</summary>
internal sealed class RevertActions<TContext>(TContext db, IServiceProvider services) where TContext : DbContext
{
    private StampedColumns stamped => services.GetRequiredService<StampedColumns>();

    [AgentAction(BuiltInActionNames.Revert, Description = "Take back an applied change: every row back to what it was before.")]
    public async Task Revert([Describe("The applied change to take back")] Guid changeSetId, CancellationToken ct)
    {
        // Read through the run's own context: an action uses only its DbContext (ADR 0003), and apply sees the same snapshot.
        var stored = await db.Set<ChangeSetRow>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == changeSetId, ct)
                  ?? throw new VetoableException($"Change {changeSetId} was not found.");
        var original = EfChangeSetStore<TContext>.FromRow(stored);
        if (original.Status != ChangeSetStatus.Applied) throw new VetoableException($"Change {changeSetId} is {original.Status}, not applied.");
        var diff = original.AppliedDiff ?? throw new VetoableException($"Change {changeSetId} has no applied diff.");

        foreach (var change in Enumerable.Reverse(diff.Changes))
        {
            var type = RevertRules.TypeOf(db.Model, change)
                       ?? throw new VetoableException($"{change.Entity} cannot be taken back automatically.");
            if (type.IsOwned()) // a change recorded before owned rows were folded into their owner (ADR 0027)
                throw new VetoableException($"{change.Entity} {change.Key} is owned by another entity; take it back by hand (ADR 0009 §3).");
            var shown = NestedFields.Of(type).ToDictionary(f => f.Path, f => f.Property, StringComparer.Ordinal);
            // A stamped field is written again by the app's own code in this run (ADR 0028 §6): not compared with what the original wrote,
            // and not set back - except to empty (a stamp the original set on a row that had none is cleared).
            bool Stamped(FieldChange f) => stamped.Of(change.Entity)?.ContainsKey(f.Field) == true;
            if (change.Fields.Any(f => !shown.TryGetValue(f.Field, out var p) || DiffCapture.IsOpaque(p))) // ADR 0019 §1
                throw new VetoableException($"{change.Entity} {change.Key} has a value Vetoable does not show; take it back by hand (ADR 0009 §3).");
            switch (change.Kind)
            {
                case ChangeKind.Modified:
                {
                    var entry = db.Entry(await Find(type, change, ct));
                    foreach (var f in change.Fields.Where(f => !Stamped(f))) RequireUnchanged(change, f, NestedFields.PropertyAt(entry, f.Field), shown[f.Field]);
                    foreach (var f in change.Fields.Where(f => !Stamped(f) || f.Before is null)) Restore(entry, f, shown[f.Field]);
                    break;
                }
                case ChangeKind.Added:
                {
                    var entry = db.Entry(await Find(type, change, ct));
                    // Deleting takes every column: each must still hold what the original wrote, the empty ones too (retro S3-2).
                    var written = change.Fields.ToDictionary(f => f.Field, StringComparer.Ordinal);
                    foreach (var (path, property) in shown.Where(x => !x.Value.IsPrimaryKey()))
                    {
                        if (!written.TryGetValue(path, out var f)) f = new FieldChange(path, null, null);
                        if (f.After != "(set by the database)" && !(stamped.Of(change.Entity)?.ContainsKey(path) ?? false)) RequireUnchanged(change, f, NestedFields.PropertyAt(entry, path), property);
                    }
                    db.Remove(entry.Entity);
                    break;
                }
                case ChangeKind.Deleted:
                {
                    if (RevertRules.GeneratedKey(type))
                        throw new VetoableException($"{change.Entity} {change.Key} had a database-generated key; re-inserting it is not supported (ADR 0009 §3).");
                    if (RevertRules.OwnedParts(type))
                        throw new VetoableException($"{change.Entity} {change.Key} has owned parts; re-inserting it is not supported (ADR 0009 §3).");
                    if (KeyTaken(type.GetRootType(), RowScopeQueries.ParseKey(type, change.Key))) // any type of the hierarchy, past query filters (recheck R2, R4)
                        throw new VetoableException($"{change.Entity} {change.Key} exists again; take it back by hand.");
                    var row = Create(type.ClrType, change);
                    var entry = db.Entry(row);
                    foreach (var f in change.Fields.Where(f => !Stamped(f))) Restore(entry, f, shown[f.Field]);
                    db.Add(row);
                    break;
                }
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A new row of the type: through a public or non-public parameterless constructor, as domain entities often have.</summary>
    private static object Create(Type clr, EntityChange change)
    {
        try { return Activator.CreateInstance(clr, nonPublic: true)!; }
        catch (MissingMethodException)
        {
            throw new VetoableException($"{change.Entity} {change.Key} cannot be created without a parameterless constructor (it may be private); take it back by hand (ADR 0009 §3).");
        }
    }

    /// <summary>
    /// Writes the value the change started from. A field of an owned row that does not exist yet gets one made first; an owned row
    /// that every field of which started empty is taken away again.
    /// </summary>
    private void Restore(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry, FieldChange f, IProperty property)
    {
        if (NestedFields.PropertyAt(entry, f.Field) is { } p) { p.CurrentValue = Parse(f.Before, property); return; }
        var parts = f.Field.Split('.');
        var at = entry;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var nav = at.Reference(parts[i]);
            if (nav.TargetEntry is null)
            {
                nav.CurrentValue = Activator.CreateInstance(nav.Metadata.TargetEntityType.ClrType, nonPublic: true);
                db.ChangeTracker.DetectChanges();
            }
            at = nav.TargetEntry!;
        }
        at.Property(parts[^1]).CurrentValue = Parse(f.Before, property);
    }

    /// <summary>Is the key used by any row of the hierarchy in the database, whatever the app's query filters hide (recheck R4)?</summary>
    private bool KeyTaken(IEntityType root, object?[] key)
    {
        if (db.ChangeTracker.Entries().Any(e => root.IsAssignableFrom(e.Metadata) && e.State != EntityState.Deleted
                && root.FindPrimaryKey()!.Properties.Select((p, i) => Equals(e.Property(p.Name).CurrentValue, key[i])).All(x => x)))
            return true;
        var method = typeof(RevertActions<TContext>).GetMethod(nameof(KeyTakenIn), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(root.ClrType);
        return (bool)method.Invoke(this, [root, key])!;
    }

    private bool KeyTakenIn<T>(IEntityType root, object?[] key) where T : class
    {
        var x = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
        System.Linq.Expressions.Expression? where = null;
        var props = root.FindPrimaryKey()!.Properties;
        for (var i = 0; i < props.Count; i++)
        {
            var member = System.Linq.Expressions.Expression.Call(typeof(EF), nameof(EF.Property), [props[i].ClrType], x, System.Linq.Expressions.Expression.Constant(props[i].Name));
            var eq = System.Linq.Expressions.Expression.Equal(member, System.Linq.Expressions.Expression.Constant(key[i], props[i].ClrType));
            where = where is null ? eq : System.Linq.Expressions.Expression.AndAlso(where, eq);
        }
        return db.Set<T>().IgnoreQueryFilters().Any(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(where!, x));
    }

    /// <summary>
    /// The row the original changed, past the app's query filters (soft delete, tenant): the key comes from the original's own diff,
    /// and the row scope of the author is still applied when the run captures the change (ADR 0006).
    /// </summary>
    private async Task<object> Find(IEntityType type, EntityChange change, CancellationToken ct)
    {
        var key = RowScopeQueries.ParseKey(type, change.Key);
        if (db.ChangeTracker.Entries().FirstOrDefault(e => e.Metadata == type && e.State != EntityState.Deleted
                && type.FindPrimaryKey()!.Properties.Select((p, i) => Equals(e.Property(p.Name).CurrentValue, key[i])).All(x => x)) is { } tracked)
            return tracked.Entity;
        var method = typeof(RevertActions<TContext>).GetMethod(nameof(FindIn), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(type.ClrType);
        return await (Task<object?>)method.Invoke(this, [type, key, ct])!
               ?? throw new VetoableException($"{change.Entity} {change.Key} no longer exists; take it back by hand.");
    }

    private async Task<object?> FindIn<T>(IEntityType type, object?[] key, CancellationToken ct) where T : class
    {
        var x = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
        System.Linq.Expressions.Expression? where = null;
        var props = type.FindPrimaryKey()!.Properties;
        for (var i = 0; i < props.Count; i++)
        {
            var member = System.Linq.Expressions.Expression.Call(typeof(EF), nameof(EF.Property), [props[i].ClrType], x, System.Linq.Expressions.Expression.Constant(props[i].Name));
            var eq = System.Linq.Expressions.Expression.Equal(member, System.Linq.Expressions.Expression.Constant(key[i], props[i].ClrType));
            where = where is null ? eq : System.Linq.Expressions.Expression.AndAlso(where, eq);
        }
        var byKey = db.Set<T>().Where(System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(where!, x));
        // The app's own filters first; only a row they hide (soft delete) is looked for past them, by the key of the original's diff.
        return await byKey.FirstOrDefaultAsync(ct) ?? await byKey.IgnoreQueryFilters().FirstOrDefaultAsync(ct);
    }

    /// <summary>The row must still hold what the original wrote: never overwrite a later change (ADR 0009 §2).</summary>
    private static void RequireUnchanged(EntityChange change, FieldChange f, Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry? p, IProperty property)
    {
        if (DiffCapture.Text(property, p?.CurrentValue) != f.After)
            throw new VetoableException($"{change.Entity} {change.Key}.{f.Field} was changed since; take it back by hand.");
    }

    /// <summary>The inverse of DiffCapture.Format for the closed set of types (ADR 0003); binary and collections are refused.</summary>
    internal static object? Parse(string? text, IProperty prop)
    {
        if (text is null) return null;
        var converter = prop.GetTypeMapping().Converter;
        var t = converter?.ProviderClrType ?? prop.ClrType;
        t = Nullable.GetUnderlyingType(t) ?? t;
        var c = CultureInfo.InvariantCulture;
        object value = t switch
        {
            _ when t == typeof(string) => text,
            _ when t == typeof(bool) => text == "true",
            _ when t == typeof(char) => text[0],
            _ when t == typeof(decimal) => decimal.Parse(text, c),
            _ when t == typeof(double) => double.Parse(text, c),
            _ when t == typeof(float) => float.Parse(text, c),
            _ when t == typeof(DateTime) => DateTime.Parse(text, c, DateTimeStyles.RoundtripKind),
            _ when t == typeof(DateTimeOffset) => DateTimeOffset.Parse(text, c, DateTimeStyles.RoundtripKind),
            _ when t == typeof(DateOnly) => DateOnly.ParseExact(text, "O", c),
            _ when t == typeof(TimeOnly) => TimeOnly.ParseExact(text, "O", c),
            _ when t == typeof(TimeSpan) => TimeSpan.ParseExact(text, "c", c),
            _ when t == typeof(Guid) => Guid.Parse(text),
            _ when t.IsEnum => Enum.Parse(t, text),
            _ when t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint)
                   || t == typeof(long) || t == typeof(ulong) => System.Convert.ChangeType(text, t, c),
            _ => throw new VetoableException($"{prop.DeclaringType.ClrType.Name}.{prop.Name} cannot be taken back automatically (ADR 0009 §3)."),
        };
        return converter is null ? value : converter.ConvertFromProvider(value);
    }
}
