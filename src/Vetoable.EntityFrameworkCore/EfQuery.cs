using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Structured filters translated to LINQ (never raw SQL), limited, read-only, shaped by the semantic model.</summary>
internal sealed class EfQuery<TContext>(IServiceScopeFactory scopes, SemanticModel model, RowScopes rowScopes) : IVetoableQuery where TContext : DbContext
{
    public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> QueryAsync(QueryRequest request, Principal? subject, CancellationToken ct)
    {
        var entity = model.Entity(request.Entity) ?? throw new VetoableException($"Unknown entity '{request.Entity}'.");
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        var type = EntityType(ctx, entity.Name);

        var x = Expression.Parameter(type.ClrType, "x");
        Expression? where = null;
        foreach (var f in request.Filters)
        {
            var field = Field(entity, f.Field);
            var member = Member(x, field.Name);
            var value = Expression.Constant(Convert(f.Value, member.Type), member.Type);
            Expression cond = f.Op switch
            {
                "eq" => Expression.Equal(member, value),
                "ne" => Expression.NotEqual(member, value),
                "gt" => Expression.GreaterThan(member, value),
                "gte" => Expression.GreaterThanOrEqual(member, value),
                "lt" => Expression.LessThan(member, value),
                "lte" => Expression.LessThanOrEqual(member, value),
                "contains" when member.Type == typeof(string) =>
                    Expression.Call(member, typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!, value),
                _ => throw new VetoableException($"Operator '{f.Op}' is not supported for '{f.Field}'."),
            };
            where = where is null ? cond : Expression.AndAlso(where, cond);
        }

        var query = Set(ctx, type.ClrType);
        if (subject is not null) query = RowScopeQueries.Scoped(query, type.ClrType, rowScopes.For(type.ClrType, RowScopes.SubjectOf(subject))); // ADR 0006
        if (where is not null) query = Call(query, nameof(Queryable.Where), type.ClrType, Expression.Lambda(where, x));
        if (request.OrderBy is { } ob)
        {
            var field = Field(entity, ob);
            var key = Expression.Lambda(Member(x, field.Name), x);
            query = (IQueryable)typeof(Queryable).GetMethods()
                .Single(m => m.Name == (request.Descending ? nameof(Queryable.OrderByDescending) : nameof(Queryable.OrderBy)) && m.GetParameters().Length == 2)
                .MakeGenericMethod(type.ClrType, key.ReturnType).Invoke(null, [query, key])!;
        }
        var limit = Math.Clamp(request.Limit, 1, IVetoableQuery.MaxLimit);
        query = (IQueryable)typeof(Queryable).GetMethod(nameof(Queryable.Take), [typeof(IQueryable<>).MakeGenericType(Type.MakeGenericMethodParameter(0)), typeof(int)])!
            .MakeGenericMethod(type.ClrType).Invoke(null, [query, limit])!;

        var rows = new List<object>();
        await foreach (var row in ToAsync(query, type.ClrType).WithCancellation(ct)) rows.Add(row);
        return rows.Select(r => Shape(entity, r)).ToList();
    }

    public async Task<IReadOnlyDictionary<string, object?>?> GetAsync(string entityName, string key, Principal? subject, CancellationToken ct)
    {
        var entity = model.Entity(entityName) ?? throw new VetoableException($"Unknown entity '{entityName}'.");
        await using var scope = scopes.CreateAsyncScope();
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        var type = EntityType(ctx, entity.Name);
        object?[] keyValues;
        try { keyValues = RowScopeQueries.ParseKey(type, key); } catch (Exception ex) when (RowScopeQueries.NotAKey(ex)) { return null; } // like missing (F11)
        var query = RowScopeQueries.ByKey(ctx, type, keyValues);
        if (subject is not null) query = RowScopeQueries.Scoped(query, type.ClrType, rowScopes.For(type.ClrType, RowScopes.SubjectOf(subject))); // ADR 0006
        query = (IQueryable)typeof(EntityFrameworkQueryableExtensions).GetMethod(nameof(EntityFrameworkQueryableExtensions.AsNoTracking))!
            .MakeGenericMethod(type.ClrType).Invoke(null, [query])!;
        object? found = null;
        await foreach (var row in ToAsync(query, type.ClrType).WithCancellation(ct)) { found = row; break; }
        return found is null ? null : Shape(entity, found); // outside the scope answers exactly like missing (F11)
    }

    internal static async Task<object?> FindByKeyAsync(DbContext ctx, IEntityType type, string key, CancellationToken ct)
    {
        var pk = type.FindPrimaryKey() ?? throw new VetoableException($"{type.ClrType.Name} has no key.");
        if (pk.Properties.Count != 1) throw new VetoableException($"{type.ClrType.Name} has a composite key; not supported yet.");
        var keyValue = System.Convert.ChangeType(key, Nullable.GetUnderlyingType(pk.Properties[0].ClrType) ?? pk.Properties[0].ClrType, CultureInfo.InvariantCulture);
        return await ctx.FindAsync(type.ClrType, [keyValue], ct);
    }

    internal static IEntityType EntityType(DbContext ctx, string name) =>
        ctx.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == name) ?? throw new VetoableException($"Unknown entity '{name}'.");

    internal static object? Convert(JsonElement v, Type target)
    {
        var t = Nullable.GetUnderlyingType(target) ?? target;
        if (v.ValueKind == JsonValueKind.Null) return null;
        if (t.IsEnum) return Enum.Parse(t, v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText(), ignoreCase: true);
        return v.Deserialize(t);
    }

    private static SemanticField Field(SemanticEntity e, string name) =>
        e.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new VetoableException($"'{e.Name}' has no visible field '{name}'.");

    private static Dictionary<string, object?> Shape(SemanticEntity e, object row) =>
        e.Fields.ToDictionary(f => f.Name, f => ValueAt(row, f.Name)); // raw: AgentView decides what an agent sees

    /// <summary>"Price" or "ShipToAddress.Street" (a field of an owned or complex type, ADR 0027): null when a part on the way is missing.</summary>
    private static object? ValueAt(object row, string path)
    {
        object? at = row;
        foreach (var part in path.Split('.'))
            at = at?.GetType().GetProperty(part)?.GetValue(at);
        return at;
    }

    private static Expression Member(Expression x, string path) => path.Split('.').Aggregate(x, (e, name) => Expression.Property(e, name));

    private static IQueryable Set(DbContext ctx, Type clr)
    {
        var set = (IQueryable)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(clr).Invoke(ctx, null)!;
        return (IQueryable)typeof(EntityFrameworkQueryableExtensions).GetMethod(nameof(EntityFrameworkQueryableExtensions.AsNoTracking))!
            .MakeGenericMethod(clr).Invoke(null, [set])!;
    }

    private static IQueryable Call(IQueryable q, string method, Type clr, LambdaExpression lambda) =>
        (IQueryable)typeof(Queryable).GetMethods().First(m => m.Name == method && m.GetParameters().Length == 2)
            .MakeGenericMethod(clr).Invoke(null, [q, lambda])!;

    private static IAsyncEnumerable<object> ToAsync(IQueryable q, Type clr) =>
        (IAsyncEnumerable<object>)typeof(EfQuery<TContext>).GetMethod(nameof(Cast), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(clr).Invoke(null, [q])!;

    private static async IAsyncEnumerable<object> Cast<T>(IQueryable q)
    {
        await foreach (var item in ((IQueryable<T>)q).AsAsyncEnumerable()) yield return item!;
    }
}
