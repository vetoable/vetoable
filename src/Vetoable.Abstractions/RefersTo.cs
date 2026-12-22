namespace Vetoable;

/// <summary>
/// The parameter holds the key of a <typeparamref name="TEntity"/> row. Before the action runs, the row must be inside the
/// subject's row scope (ADR 0006); otherwise the action is refused as if the row did not exist.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class RefersToAttribute<TEntity> : Attribute, IRefersTo
{
    public Type Entity => typeof(TEntity);
}

public interface IRefersTo
{
    Type Entity { get; }
}
