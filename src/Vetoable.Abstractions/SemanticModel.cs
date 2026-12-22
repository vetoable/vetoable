namespace Vetoable;

/// <summary>Kind of a field value as agents see it (JSON-like, provider-neutral).</summary>
public enum SemanticType { String, Integer, Decimal, Boolean, DateTime, Guid, Enum, Other }

public sealed record SemanticField(
    string Name,
    SemanticType Type,
    string? Description,
    bool Required,
    bool IsKey,
    bool ReadOnly,
    bool Sensitive,
    int? MaxLength = null,
    IReadOnlyList<string>? EnumValues = null,
    bool Money = false,
    string? Currency = null,
    bool DirectEdit = false,
    StampKind? Stamped = null);

public enum RelationshipKind { One, Many }

/// <summary>A navigation from one entity to another, e.g. Order → Refunds (Many).</summary>
public sealed record SemanticRelationship(string Name, string Target, RelationshipKind Kind, IReadOnlyList<string> ForeignKey);

public sealed record SemanticEntity(
    string Name,
    string? Description,
    bool ReadOnly,
    IReadOnlyList<SemanticField> Fields,
    IReadOnlyList<SemanticRelationship> Relationships,
    string? DisplayField = null);

public sealed record SemanticParameter(string Name, SemanticType Type, string? Description, bool Required, bool Money = false, string? Currency = null);

public sealed record SemanticAction(
    string Name,
    string? Description,
    ActionCategory Category,
    int? RequiredApprovals,
    IReadOnlyList<SemanticParameter> Parameters,
    string SignatureHash);

/// <summary>
/// What agents are allowed to know about the application: business objects, their relationships and the actions on them.
/// Built from code at startup (it is a process fact, not stored); <see cref="Hash"/> identifies the version.
/// </summary>
public sealed record SemanticModel(IReadOnlyList<SemanticEntity> Entities, IReadOnlyList<SemanticAction> Actions, string Hash)
{
    public SemanticEntity? Entity(string name) => Entities.FirstOrDefault(e => e.Name == name);
    public SemanticAction? Action(string name) => Actions.FirstOrDefault(a => a.Name == name);
}
