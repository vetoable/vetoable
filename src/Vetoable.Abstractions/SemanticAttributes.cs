namespace Vetoable;

/// <summary>Business meaning of an entity, field or action, shown to agents and approvers.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
public sealed class DescribeAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>An amount of money (a field or an action's argument): people see it in the app's currency (ADR 0016 §5).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
public sealed class MoneyAttribute : Attribute
{
    /// <summary>ISO 4217 ("USD"); null: the app's currency (VetoableOptions.Currency).</summary>
    public string? Currency { get; init; }
}

/// <summary>
/// People's words for an entity or a field of a package (ADR 0026 point 21): "Lesson" for the class <c>ProLesson</c>, "Instruction" for the field
/// <c>Text</c>. Read for a package's entities only; the app's own entities are described by the semantic model.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class LabelAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>
/// A field of a package's entity that people need not see (an epoch, a revision, an id of a row): the card leaves it out. On an entity class
/// (a counter row an apply updates to serialise a cap): the card marks its rows technical, so a window may fold them. Either way it stays in the
/// diff and in the fingerprint (ADR 0026 points 21 and 28).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class TechnicalAttribute : Attribute;

/// <summary>
/// A Guid field of a package's entity whose value is only known when the change is applied, such as the id of the suggestion it runs under
/// (<c>VetoableExecutionContext.ChangeSetId</c>, ADR 0026 point 20). On a row the change inserts it reads "(set when applied)" and is left out of the
/// fingerprint, as ADR 0021 does for the app's own volatile Guids, so the dry run and the apply may differ in it and nothing else; the applied diff keeps
/// the real value. Never a key or a foreign key. An undeclared field that differs between the two runs makes the change stale.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class VariesPerRunAttribute : Attribute;

/// <summary>
/// Read-only for assistants (ADR 0033). On a class: an assistant may read the entity, and a suggestion of an assistant that would
/// create, change or delete one of its rows is refused, whatever action it runs - when it is made and again when it is applied.
/// On a property: the field is never a direct edit (<c>vetoable.update_fields</c>), for assistants and for people; an action of the
/// app that writes it is not stopped. A person's own suggestion is not affected by either.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class AgentReadOnlyAttribute : Attribute;

/// <summary>Not visible to agents at all (e.g. password hashes, internal tokens).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
public sealed class AgentHiddenAttribute : Attribute;

/// <summary>
/// The built-in field edit (ADR 0019 §4) may change this field, for agents and people. Off by default: without any such field
/// <see cref="UpdateFieldsAction.Name"/> does not exist. Same as <c>"directEdit": true</c> in vetoable.json.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class DirectEditAttribute : Attribute;

/// <summary>The built-in field edit: changes fields marked <see cref="DirectEditAttribute"/> without any of the app's methods.</summary>
public static class UpdateFieldsAction
{
    public const string Name = "vetoable.update_fields";
}

/// <summary>Personal or confidential data: masked before it reaches a model; still visible to authorized humans.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SensitiveAttribute : Attribute;

/// <summary>Minimum number of human approvals for an action (policy may require more).</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RequiresApprovalAttribute(int approvals = 1) : Attribute
{
    public int Approvals { get; } = approvals;
}

/// <summary>What a stamped field holds (ADR 0028).</summary>
public enum StampKind
{
    /// <summary>The time of the change: LastModified, CreationTime. A date or time, read from the clock when the change is saved.</summary>
    Time,

    /// <summary>The person who made the change: LastModifiedBy, CreatorId. The author, an approver, or the person who applied it.</summary>
    Person,

    /// <summary>
    /// A concurrency token the app or its framework sets to a new value on every save: ConcurrencyStamp, a version Guid. Only a property
    /// EF Core knows as a concurrency token (<c>IsConcurrencyToken</c>) may be declared so; anything else stops startup.
    /// </summary>
    Token,
}

/// <summary>
/// The app or its framework writes this field on every save, so the dry run and the apply never write the same value (an audit
/// column, a concurrency stamp, a constructor that takes <c>DateTime.Now</c>). Its value is not part of the approval: people see
/// "(set when applied)", the fingerprint leaves it out, and Vetoable checks that what is written is a time, a person or a token
/// as declared - never a value an approver did not see (ADR 0028). Same as <c>"stamped": "time"</c> in vetoable.json.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class StampedAttribute(StampKind kind) : Attribute
{
    public StampKind Kind { get; } = kind;
}
