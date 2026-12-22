using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.Frozen;

/// <summary>
/// ADR 0029 §10: rows that the library REALLY wrote at schema version 6, before fingerprints and audit hashes had versions
/// (<c>Frozen/rows-schema6.json</c>, made once by running <see cref="UpgradeRig"/>'s old seed on that library and dumping its
/// tables). Version 1 fingerprints, version 1 hashes, the old payload casing, approvals without a fingerprint. The current
/// library can no longer write these, so the upgrade tests start from this file, never from a fresh run.
/// FROZEN: never regenerate it with a later library. It holds: one applied suggestion (through an agent), one rejected, three
/// pending (an agent alone with one approval of two, one through an agent, a person's own with a question).
/// It depends on the test shop staying as it was: the actions <c>orders.hold</c> and <c>refunds.issue</c> keep their
/// signatures, and a refund still writes the same rows; otherwise the pending suggestions go out of date at apply.
/// </summary>
public sealed record FrozenRows(List<ChangeSetRow> ChangeSets, List<ChangeSetRecordRow> Records, List<AuditRow> Audit, List<OutboxRow> Outbox, List<QuestionRow> Questions)
{
    /// <summary>When the rows were written; the tests' clock stands one hour later, so nothing in them has expired.</summary>
    public static readonly DateTimeOffset WrittenAt = new(2026, 12, 19, 4, 33, 1, TimeSpan.Zero);

    public static FrozenRows Read()
    {
        using var stream = typeof(FrozenRows).Assembly.GetManifestResourceStream("Vetoable.EntityFrameworkCore.Tests.Frozen.rows-schema6.json")
                           ?? throw new InvalidOperationException("Frozen/rows-schema6.json is not embedded.");
        return JsonSerializer.Deserialize<FrozenRows>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    /// <summary>Writes the rows into Vetoable's tables of the current shape, with the audit Seq and the record ids they had.</summary>
    public async Task WriteAsync(DbContext db)
    {
        db.Set<ChangeSetRow>().AddRange(ChangeSets);
        db.Set<OutboxRow>().AddRange(Outbox);
        db.Set<QuestionRow>().AddRange(Questions);
        await db.SaveChangesAsync();
        // The database numbers these itself: one at a time, in the old order, and the numbers must come out as they were.
        foreach (var row in Records.OrderBy(r => r.Id)) { var was = row.Id; row.Id = 0; db.Set<ChangeSetRecordRow>().Add(row); await db.SaveChangesAsync(); if (row.Id != was) throw new InvalidOperationException($"Record {was} came back as {row.Id}."); }
        foreach (var row in Audit.OrderBy(a => a.Seq))
        {
            var was = row.Seq;
            row.Seq = 0;
            row.HashVersion = 1; // what the upgrade step says of every entry that was there
            db.Set<AuditRow>().Add(row);
            await db.SaveChangesAsync();
            if (row.Seq != was) throw new InvalidOperationException($"Audit {was} came back as {row.Seq}.");
        }
    }
}

/// <summary>The clock of an app started on the frozen rows: one hour after they were written, moving on with every read.</summary>
public sealed class FrozenClock : IVetoableClock
{
    private long _reads;
    public DateTimeOffset UtcNow => FrozenRows.WrittenAt.AddHours(1).AddMilliseconds(Interlocked.Increment(ref _reads));
}
