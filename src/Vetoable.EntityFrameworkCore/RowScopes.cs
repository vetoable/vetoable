using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Row scope (ADR 0006): which rows of an entity a person may see and change. The host declares it once; Vetoable applies it to
/// every agent read, every action argument marked [RefersTo], every changed row (before and after) and every approval.
/// </summary>
internal sealed class RowScopes
{
    private readonly Dictionary<Type, Func<Principal, LambdaExpression?>> _scopes = new();
    private readonly Dictionary<Type, RowScopeKind> _kinds = new(); // what was declared, for the settings page: it never calls a scope (ADR 0030 §6)

    /// <summary>Startup fails if an entity in the semantic model has neither a scope nor AllRows.</summary>
    public bool Required { get; set; }

    public void Add<T>(Func<Principal, Expression<Func<T, bool>>> scope)
    {
        _scopes[typeof(T)] = p => scope(p);
        _kinds[typeof(T)] = RowScopeKind.Rule;
    }

    /// <summary>"No restriction", said explicitly (counts as declared when scopes are required).</summary>
    public void AllRows<T>()
    {
        _scopes[typeof(T)] = _ => null;
        _kinds[typeof(T)] = RowScopeKind.AllRows;
    }

    /// <summary>A child row is in scope when its parent is: <c>AddVia&lt;OrderLine, Order&gt;(l =&gt; l.Order)</c>.</summary>
    public void AddVia<TChild, TParent>(Expression<Func<TChild, TParent?>> via) where TParent : class
    {
        _scopes[typeof(TChild)] = p =>
        {
            if (For(typeof(TParent), p) is not { } parent) return null;
            var body = new Replace(parent.Parameters[0], via.Body).Visit(parent.Body);
            return Expression.Lambda<Func<TChild, bool>>(body, via.Parameters[0]);
        };
        _kinds[typeof(TChild)] = RowScopeKind.ViaParent;
        _parents[typeof(TChild)] = typeof(TParent);
    }

    private readonly Dictionary<Type, Type> _parents = new();

    /// <summary>What the app declared for this type (or the nearest base type that has a declaration), and for a child the parent's type: read, never run.</summary>
    internal (RowScopeKind Kind, Type? Parent) Declared(Type? clr)
    {
        for (; clr is not null && clr != typeof(object); clr = clr.BaseType)
            if (_kinds.TryGetValue(clr, out var kind)) return (kind, _parents.GetValueOrDefault(clr));
        return (RowScopeKind.None, null);
    }

    public bool IsDeclared(Type clr) => Find(clr) is not null;

    // ---- entities without a class of their own (a many-to-many join table, a property bag) ----
    // They all share one CLR type, so a scope for one of them is declared by the entity's NAME: a declaration on the shared type would
    // be a declaration for every join table of the app at once (and is refused at startup).
    private readonly Dictionary<string, Func<Principal, LambdaExpression?>> _named = new(StringComparer.Ordinal);

    /// <summary>A scope for one entity that has no class of its own, by its name in the model ("OrderTag").</summary>
    public void Add(string entity, Func<Principal, Expression<Func<Dictionary<string, object>, bool>>> scope) => (_named[entity], _namedKinds[entity]) = (p => scope(p), RowScopeKind.Rule);

    /// <summary>"No restriction" for one entity that has no class of its own. A join table is still judged by the rows at its two ends.</summary>
    public void AllRows(string entity) => (_named[entity], _namedKinds[entity]) = (_ => null, RowScopeKind.AllRows);

    private readonly Dictionary<string, RowScopeKind> _namedKinds = new(StringComparer.Ordinal);

    /// <summary>What was declared by name for an entity without a class of its own: read by the settings page, never run.</summary>
    internal RowScopeKind DeclaredFor(string entity) => _namedKinds.GetValueOrDefault(entity, RowScopeKind.None);

    /// <summary>The names declared with <see cref="Add(string, Func{Principal, Expression{Func{Dictionary{string, object}, bool}}})"/> or <see cref="AllRows(string)"/>.</summary>
    internal IReadOnlyCollection<string> Named => _named.Keys;

    /// <summary>Whether a scope (or AllRows) was declared for this entity: by its name when it has no class of its own, else by its type.</summary>
    public bool IsDeclared(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyEntityType type) => type.HasSharedClrType ? _named.ContainsKey(type.Name) : IsDeclared(type.ClrType);

    /// <summary>The filter for this person on this entity, or null when every row is allowed: by name for an entity without a class of its own.</summary>
    public LambdaExpression? For(Microsoft.EntityFrameworkCore.Metadata.IReadOnlyEntityType type, Principal subject) =>
        type.HasSharedClrType ? ForNamed(type.Name, type.ClrType, subject) : For(type.ClrType, subject);

    internal LambdaExpression? ForNamed(string entity, Type clr, Principal subject) =>
        (_named.TryGetValue(entity, out var scope) ? scope(subject) : null) ?? (subject.Kind == PrincipalKind.Customer ? NoRow(clr) : null);

    /// <summary>What is said when a row of a table with nothing to judge it by is written while the app scopes rows: what to declare.</summary>
    internal static string NothingToJudgeBy(string entity) =>
        $"{entity} has no class of its own and no foreign keys, so no row scope can be worked out for its rows. Declare one for it: " +
        $"AddRowScope(\"{entity}\", ...) or AllRows(\"{entity}\").";

    /// <summary>The app declared a row scope on something: some readers may then not see some suggestions.</summary>
    public bool Any => _scopes.Count > 0 || _named.Count > 0;

    /// <summary>A scope was declared on exactly this type (not inherited).</summary>
    public bool DeclaredOn(Type clr) => _scopes.ContainsKey(clr);

    /// <summary>The filter for this person, or null when every row is allowed.</summary>
    /// <remarks>
    /// A customer (ADR 0016 §9) sees only the rows a declared scope gives it: no scope, or AllRows, is no row for a customer -
    /// "every row" is never what a person outside the company may see by default.
    /// </remarks>
    public LambdaExpression? For(Type clr, Principal subject) =>
        Find(clr)?.Invoke(subject) ?? (subject.Kind == PrincipalKind.Customer ? NoRow(clr) : null);

    private static LambdaExpression NoRow(Type clr)
    {
        var x = Expression.Parameter(clr, "x");
        return Expression.Lambda(Expression.Constant(false), x);
    }

    private Func<Principal, LambdaExpression?>? Find(Type? clr)
    {
        for (; clr is not null && clr != typeof(object); clr = clr.BaseType)
            if (_scopes.TryGetValue(clr, out var f)) return f;
        return null;
    }

    /// <summary>The person whose rows count: the user an agent acts for, or the principal itself.</summary>
    public static Principal SubjectOf(Principal p) => p.Actor is null ? p : p.Subject;

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}

/// <summary>What the app declared about an entity's rows: nothing, a rule of its own, a parent's rule, or every row said explicitly.</summary>
internal enum RowScopeKind { None, Rule, ViaParent, AllRows }

/// <summary>Database checks for row scope, run on the caller's context (inside the run's transaction when there is one).</summary>
internal static class RowScopeQueries
{
    public static IQueryable Scoped(IQueryable query, Type clr, LambdaExpression? scope)
    {
        if (scope is not null && scope.Parameters[0].Type != clr) // a root scope applied to a derived type (final review 6, TPH)
        {
            var x = Expression.Parameter(clr, scope.Parameters[0].Name);
            scope = Expression.Lambda(new Rebind(scope.Parameters[0], x).Visit(scope.Body), x);
        }
        return ScopedCore(query, clr, scope);
    }

    private sealed class Rebind(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    private static IQueryable ScopedCore(IQueryable query, Type clr, LambdaExpression? scope) =>
        scope is null ? query : (IQueryable)typeof(Queryable).GetMethods()
            .First(m => m.Name == nameof(Queryable.Where) && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2)
            .MakeGenericMethod(clr).Invoke(null, [query, scope])!;

    public static IQueryable ByKey(DbContext ctx, IEntityType type, object?[] key)
    {
        var x = Expression.Parameter(type.ClrType, "x");
        var pk = type.FindPrimaryKey()!.Properties;
        Expression? where = null;
        for (var i = 0; i < pk.Count; i++)
        {
            var eq = Expression.Equal(Expression.Call(typeof(EF), nameof(EF.Property), [pk[i].ClrType], x, Expression.Constant(pk[i].Name)),
                Expression.Constant(key[i], pk[i].ClrType));
            where = where is null ? eq : Expression.AndAlso(where, eq);
        }
        // An entity without a class of its own shares its CLR type with others: its set is asked for by name.
        var set = type.HasSharedClrType
            ? (IQueryable)typeof(DbContext).GetMethod(nameof(DbContext.Set), [typeof(string)])!.MakeGenericMethod(type.ClrType).Invoke(ctx, [type.Name])!
            : (IQueryable)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(type.ClrType).Invoke(ctx, null)!;
        return Scoped(set, type.ClrType, Expression.Lambda(where!, x));
    }

    /// <summary>
    /// A row of a join table (an entity with no class of its own) for a WRITE: no scope can be declared on it, so it is inside a person's scope
    /// exactly when the row at each end of its foreign keys is (ADR 0006, the amendment on join tables) - the rule reading states over a diff's
    /// text in <c>EfRowScopeCheck.JoinRowVisibleAsync</c>. An end that cannot be named (no value, not the end's primary key) leaves it outside.
    /// A scope declared for the table by name is asked as well, by the caller: never instead of the ends.
    /// </summary>
    public static bool JoinRowInScope(DbContext ctx, IEntityType join, Func<IProperty, object?> value, Func<IEntityType, LambdaExpression?> scopeOf) =>
        join.GetForeignKeys().All(fk =>
        {
            if (scopeOf(fk.PrincipalEntityType) is not { } scope) return true; // every row of that end is allowed
            var key = fk.Properties.Select(value).ToArray();
            return fk.PrincipalKey.IsPrimaryKey() && key.All(v => v is not null) && InScope(ctx, fk.PrincipalEntityType, key, scope);
        });

    public static bool InScope(DbContext ctx, IEntityType type, object?[] key, LambdaExpression scope) =>
        (bool)typeof(Queryable).GetMethods().First(m => m.Name == nameof(Queryable.Any) && m.GetParameters().Length == 1)
            .MakeGenericMethod(type.ClrType).Invoke(null, [Scoped(ByKey(ctx, type, key), type.ClrType, scope)])!;

    /// <summary>
    /// What <see cref="ParseKey"/> throws for text that is no key of the type: too large, not a number, an unknown name of a
    /// converted enum. A caller answers it like a missing row.
    /// </summary>
    internal static bool NotAKey(Exception ex) =>
        ex is FormatException or InvalidCastException or OverflowException or IndexOutOfRangeException or ArgumentException or InvalidOperationException;

    /// <summary>A key as the diff shows it ("1048", "bob,admin") back to the key's CLR values.</summary>
    public static object?[] ParseKey(IEntityType type, string key)
    {
        var props = type.FindPrimaryKey()!.Properties;
        var parts = RecordKey.Split(key, props.Count); // escaped parts (review E2-1)
        return props.Select((p, i) => ParseValue(p, parts[i])).ToArray();
    }

    /// <summary>One value as the diff shows it back to the property's CLR value.</summary>
    public static object? ParseValue(IProperty p, string text)
    {
        var converter = p.GetTypeMapping().Converter;
        var target = converter?.ProviderClrType ?? p.ClrType;
        target = Nullable.GetUnderlyingType(target) ?? target;
        // An enum stored as a number is the number in a change's key and its name in a row a tool answered: the name is the same value.
        var clr = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
        if (clr.IsEnum && target != typeof(string) && !target.IsEnum && Array.IndexOf(Enum.GetNames(clr), text) >= 0) return Enum.Parse(clr, text);
        object? value = target == typeof(Guid) ? Guid.Parse(text)
            : target.IsEnum ? Enum.Parse(target, text)
            : target == typeof(DateTimeOffset) ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture)
            : Convert.ChangeType(text, target, CultureInfo.InvariantCulture);
        return converter is null ? value : converter.ConvertFromProvider(value);
    }
}

/// <summary>E11: an approver sees every changed row as it is now (rows the change creates are checked at apply).</summary>
internal sealed partial class EfRowScopeCheck<TContext>(IServiceScopeFactory scopes, RowScopes rowScopes) : IRowScopeCheck where TContext : DbContext
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Type?> _clr = new(StringComparer.Ordinal);

    /// <summary>The one way an entity name of a diff or a record becomes a model type: a name the model does not know is no entity.</summary>
    private static IEntityType? Resolve(DbContext ctx, string entity) =>
        ctx.Model.GetEntityTypes().Where(t => (t.HasSharedClrType ? t.Name : t.ClrType.Name) == entity) // a join table is named as the diff names it; its scope is its two ends' (JoinRowVisibleAsync)
            .OrderBy(t => t.IsOwned()).FirstOrDefault(); // an owned type is known: its scope is its owner's row

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Shared, bool Ends)> _shape = new(StringComparer.Ordinal);

    /// <summary>
    /// What judges a row of this entity for this person (ADR 0006). <c>Filter</c>: its own scope, null when every row is allowed - declared by
    /// name for an entity without a class of its own. <c>ByEnds</c>: such an entity with foreign keys (a join table) is ALSO judged by the rows
    /// at its ends, whatever is declared for it. <c>Nothing</c>: no class, no foreign keys and no scope, in an app that scopes rows - nothing to
    /// judge it by, so it is hidden (an app that declares no row scope at all hides nothing).
    /// </summary>
    private async Task<(bool Known, LambdaExpression? Filter, bool ByEnds, bool Nothing)> FilterAsync(Principal person, string entity)
    {
        if (!_clr.TryGetValue(entity, out var clr))
        {
            await using var scope = scopes.CreateAsyncScope();
            var type = Resolve(scope.ServiceProvider.GetRequiredService<TContext>(), entity);
            _shape[entity] = (type?.HasSharedClrType == true, type?.GetForeignKeys().Any() == true);
            clr = _clr[entity] = type?.ClrType;
        }
        if (clr is null) return (false, null, false, false);
        var subject = RowScopes.SubjectOf(person);
        var (shared, ends) = _shape.GetValueOrDefault(entity);
        if (!shared) return (true, rowScopes.For(clr, subject), false, false);
        return (true, rowScopes.ForNamed(entity, clr, subject), ends && rowScopes.Any, !ends && rowScopes.Any && !rowScopes.Named.Contains(entity));
    }

    public async Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet cs, CancellationToken ct)
    {
        foreach (var change in cs.Diff.Changes.Where(c => c.Kind != ChangeKind.Added))
            if (!await CanSeeRowAsync(approver, new RecordRef(change.Entity, change.Key), ct)) return false;
        return true;
    }

    /// <summary>
    /// A row of a diff: a changed or deleted one by its key as it is now; one the change creates by its real key once applied
    /// (the applied diff), before that by the scope evaluated against the proposed values in memory. A scope that cannot be
    /// evaluated for an unsaved row (a function only the database knows, a parent that is itself new) leaves it hidden.
    /// </summary>
    public async Task<bool> CanSeeChangeAsync(Principal person, EntityChange change, CancellationToken ct)
    {
        var (known, filter, byEnds, nothing) = await FilterAsync(person, change.Entity);
        if (!known || nothing) return false;
        // A join row: by its two ends (and the end it was re-pointed from) - and then by its own scope too, when one is declared for it.
        if (byEnds && !await JoinRowVisibleAsync(person, change.Entity, change.Key, change, ct)) return false;
        if (change.Kind == ChangeKind.Modified) return await InOwnScopeAsync(change.Entity, change.Key, filter);
        if (filter is null) return true;
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        if (Resolve(ctx, change.Entity) is not { } type) return false;
        if (!RecordRef.IsNotARecordYet(change)) // a real key (the app's own, an applied row's, a deleted row's): the row itself if it exists
        {
            try
            {
                var key = RowScopeQueries.ParseKey(type, change.Key);
                if ((bool)typeof(Queryable).GetMethods().First(m => m.Name == nameof(Queryable.Any) && m.GetParameters().Length == 1)
                        .MakeGenericMethod(type.ClrType).Invoke(null, [RowScopeQueries.ByKey(ctx, type, key)])!)
                {
                    // The row is there: the database answers for it, as for any row.
                    if (!RowScopeQueries.InScope(ctx, type, key, filter)) return false;
                    // For a delete the row that is there is usually the very row it will delete (it still waits): it holds every value the
                    // change recorded, and the database's answer is the answer. A row that does not is another row - a later one under the
                    // old key, or the row changed since. Then what the change holds is asked as well, in memory, and it must say "yes":
                    // when the old row cannot be judged (a shadow column, a function only the database has, a value that cannot be read
                    // back) the suggestion is hidden, so a new row never shows its tenant another tenant's delete. The one who asked
                    // still sees it; such a suggestion can only end out of date.
                    if (change.Kind != ChangeKind.Deleted || await IsTheRowItHoldsAsync(ctx, type, change, ct)) return true;
                    return await ProposedInScopeAsync(ctx, type, change, filter, ct) == true;
                }
            }
            catch (Exception ex) when (RowScopeQueries.NotAKey(ex) || type.HasSharedClrType && ex is not OperationCanceledException) { return false; }
        }
        // No such row: one the change will create is judged by the values it proposes; one it deleted (the delete is applied) by the
        // values it had, which the change holds - so whoever saw the row still sees what deleted it. "Cannot say" hides, here as above.
        return await ProposedInScopeAsync(ctx, type, change, filter, ct) == true;
    }

    /// <summary>Whether the row under this key still holds every value the change recorded of it: then it is the row the delete is about, not a later one.</summary>
    private static async Task<bool> IsTheRowItHoldsAsync(DbContext ctx, IEntityType type, EntityChange change, CancellationToken ct)
    {
        if (await ReadStoredAsync(ctx, type, change.Key, ct) is not { } stored) return false;
        foreach (var f in change.Fields)
        {
            if (f.Before == StampedColumns.Placeholder || !stored.TryGetValue(f.Field, out var now)) continue; // not a value, or not a column of the row itself
            if (now != f.Before) return false;
        }
        return true; // nothing it recorded differs
    }

    /// <summary>
    /// A new row seen through the scope, from the values the change proposes. Fails closed (ADR 0027, 0028): a member the scope reads
    /// that cannot be given its proposed value - "(set when applied)", a value only the database makes, a reference to another new
    /// row, a path that is not a property, a parent that cannot be loaded - is never given the default of the type.
    /// Three answers: true, false (the scope ran and said no), and null - it cannot say. Every caller hides on anything but true; the
    /// difference is kept so that "cannot say" is never mistaken for an answer.
    /// </summary>
    private static async Task<bool?> ProposedInScopeAsync(DbContext ctx, IEntityType type, EntityChange change, LambdaExpression filter, CancellationToken ct)
    {
        try
        {
            var gone = change.Kind == ChangeKind.Deleted; // the "before" image of a row that is no longer there
            if (gone && change.Fields.Count == 0) return null; // nothing was kept of it
            var reads = ScopeReads.Of(filter);
            var known = NestedFields.Of(type).ToDictionary(f => f.Path, f => f.Property, StringComparer.Ordinal);
            var row = Activator.CreateInstance(type.ClrType, nonPublic: true)!;
            foreach (var f in change.Fields)
            {
                var read = reads.Contains(f.Field) || known.TryGetValue(f.Field, out var fp) && fp.GetContainingForeignKeys().Any(k => k.DependentToPrincipal is { } n && reads.Contains(n.Name));
                var text = gone ? f.Before : f.After;
                if (text is null) continue; // empty: the property keeps its default, which is empty
                if (!known.TryGetValue(f.Field, out var p)) { if (read) return null; continue; }
                // A key the database makes is made at apply. A key the app chose (a tenant in a composite key, a code) is a proposed value like any other.
                if (!gone && p.IsPrimaryKey() && p.ValueGenerated != ValueGenerated.Never) { if (read) return null; continue; }
                object? value;
                try { value = gone || f.Ref is null ? RowScopeQueries.ParseValue(p, text) : throw new FormatException("a reference to another new row"); }
                catch (Exception ex) when (RowScopeQueries.NotAKey(ex) || ex is FormatException) { if (read) return null; continue; }
                if (!SetAt(row, f.Field, p, value) && read) return null;
            }
            if (!await LoadParentsAsync(ctx, type, row, 3, reads, "", ct)) return null;
            return (bool)filter.Compile().DynamicInvoke(row)!;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; } // cannot say
    }

    /// <summary>Sets a property at a path ("Price", "ShipTo.Country"), making the owned or complex objects on the way; false when it cannot.</summary>
    private static bool SetAt(object row, string path, IProperty p, object? value)
    {
        if (row is IDictionary<string, object> bag) // an entity without a class of its own: its values are the bag's entries
        {
            if (value is not null) bag[path] = value;
            return true;
        }
        var parts = path.Split('.');
        var target = row;
        foreach (var part in parts[..^1])
        {
            var pi = target.GetType().GetProperty(part, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (pi is null) return false;
            var next = pi.GetValue(target);
            if (next is null)
            {
                if (pi.SetMethod is null) return false;
                next = Activator.CreateInstance(pi.PropertyType, nonPublic: true);
                pi.SetValue(target, next);
            }
            target = next!;
        }
        if (p.PropertyInfo is not { SetMethod: not null } && p.FieldInfo is null) return false;
        Set(p, target, value);
        return true;
    }

    private static void Set(IProperty p, object row, object? value)
    {
        if (p.PropertyInfo is { } pi && pi.SetMethod is not null) pi.SetValue(row, value);
        else p.FieldInfo?.SetValue(row, value);
    }

    /// <summary>
    /// The parents the proposed row points to by its foreign keys, read from the database, so a scope "through a parent" can run on it.
    /// A parent the scope reads that is named but not found (or whose key is a reference to a new row) makes the row not visible.
    /// </summary>
    private static async Task<bool> LoadParentsAsync(DbContext ctx, IEntityType type, object row, int depth, IReadOnlySet<string> reads, string at, CancellationToken ct)
    {
        if (depth == 0) return true;
        foreach (var fk in type.GetForeignKeys().Where(f => !f.IsOwnership && f.DependentToPrincipal?.PropertyInfo is not null && f.PrincipalKey.IsPrimaryKey()))
        {
            var nav = at + fk.DependentToPrincipal!.Name;
            var values = fk.Properties.Select(p => p.PropertyInfo?.GetValue(row) ?? p.FieldInfo?.GetValue(row)).ToArray();
            var named = reads.Contains(nav);
            if (values.Any(v => v is null || v.Equals(Activator.CreateInstance(v.GetType())))) { if (named && fk.Properties.Any(p => !p.IsNullable)) return false; continue; } // no parent named (or one not given yet)
            if (await ctx.FindAsync(fk.PrincipalEntityType.ClrType, values, ct) is not { } parent) { if (named) return false; continue; }
            fk.DependentToPrincipal.PropertyInfo!.SetValue(row, parent);
            if (!await LoadParentsAsync(ctx, fk.PrincipalEntityType, parent, depth - 1, reads, nav + ".", ct)) return false;
        }
        return true;
    }

    /// <summary>ADR 0016 §2: the row as it is now, under the person's scope; an entity without a scope hides no row; an entity the model does not know hides itself.</summary>
    public async Task<bool> CanSeeRowAsync(Principal person, RecordRef record, CancellationToken ct)
    {
        var (known, filter, byEnds, nothing) = await FilterAsync(person, record.Entity);
        if (!known || nothing) return false;
        if (byEnds && !await JoinRowVisibleAsync(person, record.Entity, record.Key, null, ct)) return false;
        return await InOwnScopeAsync(record.Entity, record.Key, filter);
    }

    /// <summary>The row as it is now under the entity's own scope (for a join table: after its ends were asked). A scope that cannot be run on such a table hides the row.</summary>
    private async Task<bool> InOwnScopeAsync(string entity, string keyText, LambdaExpression? filter)
    {
        if (filter is null) return true;
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        if (Resolve(ctx, entity) is not { } type) return false;
        object?[] key;
        try { key = RowScopeQueries.ParseKey(type, keyText); }
        catch (Exception ex) when (RowScopeQueries.NotAKey(ex)) { return false; }
        try { return RowScopeQueries.InScope(ctx, type, key, filter); }
        catch (Exception ex) when (type.HasSharedClrType && ex is not OperationCanceledException) { return false; } // a rule the database cannot run for this table: not visible, never an error page
    }
}
