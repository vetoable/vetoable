using System.Text.Json;

namespace Vetoable;

/// <summary>A structured filter instead of raw SQL: field, operator (eq, ne, gt, gte, lt, lte, contains), value.</summary>
public sealed record QueryFilter(string Field, string Op, JsonElement Value);

public sealed record QueryRequest(string Entity, IReadOnlyList<QueryFilter> Filters, string? OrderBy = null, bool Descending = false, int Limit = 20);

/// <summary>Read access shaped by the semantic model (hidden fields never leave). Values are raw: anything for an agent goes through AgentView.</summary>
public interface IVetoableQuery
{
    public const int MaxLimit = 50;
    public const string Masked = "***";

    /// <param name="subject">Whose row scope applies (ADR 0006); null only for the app's own trusted reads.</param>
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> QueryAsync(QueryRequest request, Principal? subject, CancellationToken ct);
    Task<IReadOnlyDictionary<string, object?>?> GetAsync(string entity, string key, Principal? subject, CancellationToken ct);
}
