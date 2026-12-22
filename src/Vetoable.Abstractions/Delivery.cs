namespace Vetoable;

/// <summary>A row of the outbox handed to a handler. <see cref="Id"/> is the idempotency key: a handler may see it twice.</summary>
public sealed record OutboxMessage(string Id, Guid ChangeSetId, string Kind, string Description, string PayloadJson);

/// <summary>Delivers effects of one kind ("email", ...) after the change is committed (ADR 0005 §2).</summary>
public interface IVetoableEffectHandler
{
    string Kind { get; }
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}

/// <summary>Receives every ChangeSet event (CloudEvents JSON in PayloadJson), in order per ChangeSet, at least once.</summary>
public interface IVetoableEventHandler
{
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}
