namespace Vetoable;

/// <summary>
/// Marks a service method as a business action agents (and humans) may propose.
/// It runs through the app's own logic in dry-run and again at apply.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class AgentActionAttribute(string name) : Attribute
{
    public string Name { get; } = name;
    public string? Description { get; init; }
    /// <summary>The action in people's words, short ("Refund"): the title of its changes for people (ADR 0016 §5).</summary>
    public string? Label { get; init; }
    /// <summary>The action that takes this one back with the same arguments (ADR 0009 §2): a business undo.</summary>
    public string? Undo { get; init; }
    public ActionCategory Category { get; init; } = ActionCategory.Ordinary;
}

/// <summary>
/// The named right that decides who may propose and approve an action of a package (ADR 0026 point 6). Required on every action
/// registered with <c>AddPackageActions</c>; the host's CanProposeAsync and CanApproveAsync are not asked for it.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ActionRightAttribute(string right) : Attribute
{
    public string Right { get; } = right;

    /// <summary>
    /// The name of a parameter of the action method that holds what the right is about (ADR 0026 point 19): a string, Guid, integer or enum
    /// ("action"). The core asks <c>CanAsync(person, right, thatArgument)</c> on propose, approve and apply. Null: the resource is the action's name.
    /// </summary>
    public string? ResourceArgument { get; init; }
}

/// <summary>Side effects (emails, messages, webhooks) must go through here: recorded in dry-run, dispatched only after apply (R6).</summary>
public interface IVetoableOutbox
{
    void Enqueue(string kind, string description, string payloadJson = "{}");

    /// <summary>
    /// A reference to a row, to put into an effect's description or payload (ADR 0004 §7). Inside a run the row may be one the
    /// change creates: approvers see its placeholder ("+1"), the delivered effect carries the real key. Outside a run the row's key
    /// must already be known (saved, or set by the app).
    /// </summary>
    string Ref(object row);

    /// <summary>
    /// A field of a row, to put into an effect's description or payload in place of its value (ADR 0016 §12): a recipient, a
    /// name. The effect keeps a reference, never the value; the handler gets the value at delivery, a person sees it only if
    /// they may read that field, else ***. Outside a run (no one reviews the effect) it is the value itself.
    /// Prefer <see cref="VetoableOutboxExtensions.Field{T}"/>: <c>outbox.Field(customer, c =&gt; c.Email)</c>.
    /// </summary>
    string Field(object row, string field);
}

public static class VetoableOutboxExtensions
{
    /// <summary><c>outbox.Field(customer, c =&gt; c.Email)</c>: see <see cref="IVetoableOutbox.Field(object, string)"/>.</summary>
    public static string Field<T>(this IVetoableOutbox outbox, T row, System.Linq.Expressions.Expression<Func<T, object?>> field) where T : class
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(field);
        var body = field.Body is System.Linq.Expressions.UnaryExpression { NodeType: System.Linq.Expressions.ExpressionType.Convert } u ? u.Operand : field.Body;
        return body is System.Linq.Expressions.MemberExpression { Expression: System.Linq.Expressions.ParameterExpression } m
            ? outbox.Field(row, m.Member.Name)
            : throw new ArgumentException("outbox.Field takes one field of the row: c => c.Email.", nameof(field));
    }
}
