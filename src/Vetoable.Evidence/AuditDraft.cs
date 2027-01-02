namespace Vetoable;

/// <summary>Audit content before the store assigns Seq and the hash chain.</summary>
/// <remarks>
/// <see cref="AtUtc"/> is rounded down to whole microseconds here, the one place every writer passes through: the entry is hashed
/// from this value and read back from the database, and PostgreSQL keeps microseconds while a Linux clock has 100 ns. A caller
/// cannot forget the rounding, and the chain verifies on every provider.
/// </remarks>
public sealed record AuditDraft(Guid ChangeSetId, string Event, string ActorId, DateTimeOffset AtUtc, string PayloadJson)
{
    // Both paths round: the initializer (it writes the field directly, past the accessor) and the accessor, so
    // `with { AtUtc = ... }` cannot skip it either.
    public DateTimeOffset AtUtc { get; init => field = Micro(value); } = Micro(AtUtc);

    static DateTimeOffset Micro(DateTimeOffset t) => new(t.Ticks - t.Ticks % 10, t.Offset);
}
