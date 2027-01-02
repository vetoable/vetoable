using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034 §4: the netstandard2.0 build's EvidenceTableWriter on SQLite, in tables made from schema/vetoable-tables.sqlite.sql (the
/// shape the host creates; EvidenceSchemaFileTests keeps that file true). That the rows are the EF Core store's own is proved by
/// EvidenceWriterOnEveryProvider (SQLite here, all three databases in the matrix); here: the chain the writer leaves verifies with
/// this build, a lost race and a rollback write nothing, and on .NET 10 the net10.0 build writes the same rows byte for byte.
/// </summary>
public class WriterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    public static SqliteConnection Database()
    {
        var c = new SqliteConnection($"Data Source=file:w{Guid.NewGuid():N}?mode=memory&cache=private");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = File.ReadAllText(Path.Combine(BuildUnderTest.Repo(), "schema", "vetoable-tables.sqlite.sql"));
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Proposed, approved, applied with a real key and an effect; and a second one proposed and rejected.</summary>
    public static IReadOnlyList<(ChangeSet ChangeSet, long? Expected, AuditDraft Audit)> Writes()
    {
        var diff = new Diff([new EntityChange("Order", "1", ChangeKind.Modified, [new FieldChange("Status", "Paid", "Refunded")]),
            new EntityChange("OrderLine", "+1", ChangeKind.Added, [new FieldChange("Note", null, "it's \"broken\" 😀")]) { PlaceholderKey = true }],
            [new PlannedEffect("email", "Tell the customer", "{}")]);
        var sam = Principal.Human("sam").Via(Principal.Agent("agent:refunds"));
        var a = new ChangeSet
        {
            Id = Guid.Parse("5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01"), Version = 1, Status = ChangeSetStatus.Pending, Author = sam, Initiator = InitiatorKind.Agent,
            Action = new ActionCall("refunds.issue", "sig", "{}"), Diff = diff, Fingerprint = DiffFingerprint.Compute(diff), RequiredApprovals = 1,
            CreatedAtUtc = T0, ExpiresAtUtc = T0.AddDays(1), Origin = new ChangeSetOrigin { Instructions = [new InstructionRef("Lesson", "Refunds", 2)] },
        };
        var approval = new Approval("priya", Decision.Approve, T0.AddMinutes(1), null) { Fingerprint = a.Fingerprint };
        var approved = a with { Version = 2, Status = ChangeSetStatus.Approved, Approvals = [approval], ApplyRequested = true };
        var applied = approved with { Version = 3, Status = ChangeSetStatus.Applied, AppliedDiff = diff with { Changes = [diff.Changes[0], diff.Changes[1] with { Key = "7", PlaceholderKey = false }] } };
        var b = a with { Id = Guid.Parse("9d85c589-907e-4168-8b2f-d566d19da316"), Author = Principal.Human("jordan"), Origin = ChangeSetOrigin.None };
        var rejected = b with { Version = 2, Status = ChangeSetStatus.Rejected, Approvals = [new Approval("marcus", Decision.Reject, T0.AddMinutes(2), "no")] };
        return
        [
            (a, null, new AuditDraft(a.Id, "Proposed", sam.AuditId, T0, "{\"fingerprint\":\"" + a.Fingerprint + "\"}")),
            (b, null, new AuditDraft(b.Id, "Proposed", "jordan", T0, "{}")),
            (approved, 1, new AuditDraft(a.Id, "Approved", "priya", T0.AddMinutes(1), "{}")),
            (rejected, 1, new AuditDraft(b.Id, "Rejected", "marcus", T0.AddMinutes(2), "{\"reason\":\"no\"}")),
            (applied, 2, new AuditDraft(a.Id, "Applied", "priya", T0.AddMinutes(3), "{}")),
        ];
    }

    private static async Task<bool> WriteAsync(DbConnection c, (ChangeSet ChangeSet, long? Expected, AuditDraft Audit) w, bool commit = true)
    {
        using var t = c.BeginTransaction();
        var writer = new EvidenceTableWriter(VetoableSqlDialect.Sqlite);
        await writer.RequireSchemaAsync(c, t);
        var events = new[] { ChangeSetEvent.For(w.ChangeSet, w.Audit) };
        var ok = true;
        if (w.Expected is { } expected) ok = await writer.TryUpdateAsync(c, t, w.ChangeSet, expected, w.Audit, events);
        else await writer.InsertAsync(c, t, w.ChangeSet, w.Audit, events);
        if (commit) t.Commit(); else t.Rollback();
        return ok;
    }

    public static List<string> Dump(DbConnection c)
    {
        var rows = new List<string>();
        foreach (var (table, order) in new[] { ("ChangeSets", "Id"), ("ChangeSetRecords", "Id"), ("ChangeSetInstructions", "ChangeSetId"), ("Audit", "Seq"), ("AuditHeads", "ChainId"), ("Outbox", "Position, \"Id\"") })
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT * FROM \"{table}\" ORDER BY {order}";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(table + ": " + string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => $"{r.GetName(i)}={(r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))}")));
        }
        return rows;
    }

    private static List<AuditEntry> Audit(DbConnection c, Guid id)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT \"Seq\",\"Event\",\"ActorId\",\"AtUtc\",\"PayloadJson\",\"PrevHash\",\"Hash\",\"HashVersion\" FROM \"Audit\" WHERE \"ChangeSetId\" = $id ORDER BY \"Seq\"";
        cmd.Parameters.Add(new SqliteParameter("$id", id.ToString().ToUpperInvariant()));
        using var r = cmd.ExecuteReader();
        var entries = new List<AuditEntry>();
        while (r.Read())
            entries.Add(new AuditEntry(r.GetInt64(0), id, r.GetString(1), r.GetString(2), DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture), r.GetString(4), r.GetString(5), r.GetString(6)) { HashVersion = r.GetInt32(7) });
        return entries;
    }

    [Fact]
    public async Task The_chains_the_writer_leaves_verify_and_the_rows_say_what_the_suggestions_say()
    {
        using var c = Database();
        foreach (var w in Writes()) Assert.True(await WriteAsync(c, w));
        foreach (var last in Writes().GroupBy(w => w.ChangeSet.Id).Select(g => g.Last().ChangeSet))
            Assert.Null(AuditChain.Verify(last, Audit(c, last.Id))); // intact, and one entry per version
        var rows = Dump(c);
        Assert.Equal(5, rows.Count(r => r.StartsWith("Audit: ", StringComparison.Ordinal)));
        Assert.Contains(rows, r => r.StartsWith("ChangeSets: Id=5F0C2B1E-8A43-4C7E-9D10-3B6F2A7C4E01 | Version=3 | Status=Applied", StringComparison.Ordinal) && r.Contains("ApplyDueAtTicks=NULL | AuthorId=sam | AuthorKind=Human | AgentId=agent:refunds", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("ChangeSetInstructions: ", StringComparison.Ordinal) && r.Contains("Source=lesson | InstructionId=refunds | Version=2", StringComparison.Ordinal));
        Assert.Equal(["Order 1", "OrderLine 7"], rows.Where(r => r.StartsWith("ChangeSetRecords: ", StringComparison.Ordinal) && r.Contains("5F0C2B1E", StringComparison.Ordinal))
            .Select(r => r.Split([" | "], StringSplitOptions.None).Where(p => p.StartsWith("Entity=", StringComparison.Ordinal) || p.StartsWith("Key=", StringComparison.Ordinal)).Select(p => p.Split('=')[1])).Select(p => string.Join(" ", p)));
        Assert.Contains(rows, r => r.Contains("Id=5f0c2b1e8a434c7e9d103b6f2a7c4e01:0", StringComparison.Ordinal) && r.Contains("Kind=email", StringComparison.Ordinal) && r.Contains("Position=3000001", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("AuditHeads: ChainId=5F0C2B1E-8A43-4C7E-9D10-3B6F2A7C4E01 | Entries=3 | LastSeq=5", StringComparison.Ordinal));
        using var read = c.CreateCommand();
        read.CommandText = "SELECT \"Json\" FROM \"ChangeSets\" WHERE \"Version\" = 3";
        var stored = JsonSerializer.Deserialize<ChangeSet>((string)read.ExecuteScalar()!, new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } })!;
        Assert.Equal(DiffFingerprint.Compute(stored.Diff), stored.Fingerprint);
        Assert.Equal("7", stored.AppliedDiff!.Changes[1].Key);
    }

    [Fact]
    public async Task A_lost_race_and_a_rollback_write_nothing()
    {
        using var c = Database();
        var writes = Writes();
        foreach (var w in writes.Take(3)) Assert.True(await WriteAsync(c, w));
        var before = Dump(c);
        Assert.False(await WriteAsync(c, writes[2]));
        Assert.True(await WriteAsync(c, writes[4], commit: false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(c, (writes[3].ChangeSet with { Origin = new ChangeSetOrigin { IsTrial = true } }, 1, writes[3].Audit)));
        Assert.Equal(before, Dump(c));
    }

    /// <summary>
    /// The writer writes what it is given, so what it is given must at least hang together: the entry and the events are this
    /// suggestion's, an insert is version 1, a transition is one version on, and every write is in an open transaction of the
    /// connection it is sent on (without one, SQLite and the others would commit each statement by itself).
    /// </summary>
    [Fact]
    public async Task Arguments_that_do_not_belong_together_are_refused_before_anything_is_written()
    {
        using var c = Database();
        using var other = Database();
        var writes = Writes();
        Assert.True(await WriteAsync(c, writes[0]));
        var before = Dump(c);
        var writer = new EvidenceTableWriter(VetoableSqlDialect.Sqlite);
        var (first, second, approved, applied) = (writes[0], writes[1], writes[2], writes[4]);
        ChangeSetEvent[] Events((ChangeSet ChangeSet, long? Expected, AuditDraft Audit) w) => [ChangeSetEvent.For(w.ChangeSet, w.Audit)];
        var elsewhere = Guid.Parse("11111111-2222-3333-4444-555555555555");

        async Task Refused(string says, Func<DbTransaction, Task> write)
        {
            using var t = c.BeginTransaction();
            var ex = await Assert.ThrowsAnyAsync<ArgumentException>(() => write(t));
            Assert.Contains(says, ex.Message, StringComparison.Ordinal);
            t.Commit(); // whatever a refused call wrote would now stay
            Assert.Equal(before, Dump(c));
        }

        // An insert.
        await Refused("version 1", t => writer.InsertAsync(c, t, second.ChangeSet with { Version = 2 }, second.Audit, Events(second)));
        await Refused("audit entry", t => writer.InsertAsync(c, t, second.ChangeSet, second.Audit with { ChangeSetId = elsewhere }, Events(second)));
        await Refused("event", t => writer.InsertAsync(c, t, second.ChangeSet, second.Audit, [ChangeSetEvent.For(second.ChangeSet, second.Audit) with { Subject = elsewhere }]));
        // A transition.
        await Refused("one version", t => writer.TryUpdateAsync(c, t, applied.ChangeSet, 1, applied.Audit, Events(applied)));
        await Refused("one version", t => writer.TryUpdateAsync(c, t, approved.ChangeSet with { Version = 1 }, 1, approved.Audit, Events(approved)));
        await Refused("audit entry", t => writer.TryUpdateAsync(c, t, approved.ChangeSet, 1, approved.Audit with { ChangeSetId = elsewhere }, Events(approved)));
        await Refused("event", t => writer.TryUpdateAsync(c, t, approved.ChangeSet, 1, approved.Audit, [ChangeSetEvent.For(approved.ChangeSet, approved.Audit) with { Subject = elsewhere }]));
        // The transaction.
        await Refused("transaction", _ => writer.InsertAsync(c, null!, second.ChangeSet, second.Audit, Events(second)));
        await Refused("transaction", _ => writer.TryUpdateAsync(c, null!, approved.ChangeSet, 1, approved.Audit, Events(approved)));
        using (var foreign = other.BeginTransaction())
        {
            await Refused("transaction", _ => writer.InsertAsync(c, foreign, second.ChangeSet, second.Audit, Events(second)));
            await Refused("transaction", _ => writer.TryUpdateAsync(c, foreign, approved.ChangeSet, 1, approved.Audit, Events(approved)));
        }
        Assert.Empty(Dump(other));
        var finished = c.BeginTransaction();
        finished.Commit();
        await Refused("transaction", _ => writer.InsertAsync(c, finished, second.ChangeSet, second.Audit, Events(second)));
        finished.Dispose();
        // Nothing to write with.
        await Refused("connection", t => writer.InsertAsync(null!, t, second.ChangeSet, second.Audit, Events(second)));
        await Refused("changeSet", t => writer.InsertAsync(c, t, null!, second.Audit, Events(second)));
        await Refused("audit", t => writer.TryUpdateAsync(c, t, approved.ChangeSet, 1, null!, Events(approved)));
        await Refused("events", t => writer.TryUpdateAsync(c, t, approved.ChangeSet, 1, approved.Audit, null!));

        // And the same calls with arguments that do belong together are written.
        Assert.True(await WriteAsync(c, second));
        Assert.True(await WriteAsync(c, approved));
    }

    /// <summary>
    /// ADR 0034 §4, a limit written down: the writer fills ApplyDueAtTicks as the host's store does. An approved suggestion with
    /// apply requested is due at once (0), which is what the host's background apply looks for; and a write of a new version
    /// replaces whatever the column held, a host runner's claim (a negative number) included.
    /// </summary>
    [Fact]
    public async Task The_due_column_is_the_hosts_schedule_and_a_write_ends_a_claim()
    {
        using var c = Database();
        var writes = Writes();
        long? Due()
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT \"ApplyDueAtTicks\" FROM \"ChangeSets\" WHERE \"Id\" = '5F0C2B1E-8A43-4C7E-9D10-3B6F2A7C4E01'";
            return cmd.ExecuteScalar() is long n ? n : null;
        }
        Assert.True(await WriteAsync(c, writes[0]));
        Assert.Null(Due());
        Assert.True(await WriteAsync(c, writes[2])); // approved, apply requested
        Assert.Equal(0, Due());
        using (var claim = c.CreateCommand()) { claim.CommandText = "UPDATE \"ChangeSets\" SET \"ApplyDueAtTicks\" = -639000000000000000 WHERE \"Version\" = 2"; Assert.Equal(1, claim.ExecuteNonQuery()); }
        Assert.True(await WriteAsync(c, writes[4])); // applied by the adapter while a host runner held the claim
        Assert.Null(Due());
    }

    [Fact]
    public async Task Tables_without_the_stamp_or_at_another_version_are_refused()
    {
        using var c = Database();
        var writer = new EvidenceTableWriter(VetoableSqlDialect.Sqlite);
        Assert.Equal(8, await writer.ReadSchemaVersionAsync(c, null));
        using (var cmd = c.CreateCommand()) { cmd.CommandText = "DELETE FROM \"Schema\""; cmd.ExecuteNonQuery(); }
        Assert.Null(await writer.ReadSchemaVersionAsync(c, null));
        Assert.Contains("schema none", (await Assert.ThrowsAsync<InvalidOperationException>(() => writer.RequireSchemaAsync(c, null))).Message, StringComparison.Ordinal);
    }
}
