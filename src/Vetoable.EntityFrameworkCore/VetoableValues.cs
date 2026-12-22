using System.Globalization;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Scoped: records in dry-run, replays at apply, real values otherwise (ADR 0002).</summary>
internal sealed class VetoableValues(VetoableExecutionContext exec) : IVetoableValues
{
    public DateTimeOffset UtcNow() =>
        // Whole microseconds: what PostgreSQL and SQL Server keep. Linux clocks tick in 100 ns, macOS in 1 µs (found by CI, sprint 4).
        DateTimeOffset.Parse(exec.NextValue("t", () => Microseconds(DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture)),
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    public DateTimeOffset UtcNowForRules() => DateTimeOffset.UtcNow;

    private static DateTimeOffset Microseconds(DateTimeOffset t) => t.AddTicks(-(t.Ticks % TimeSpan.TicksPerMicrosecond));

    public Guid NewGuid() => Guid.Parse(exec.NextValue("g", () => Guid.CreateVersion7().ToString()));
}
