// The SQLite cases of tests/Vetoable.Matrix.Tests/EvidenceWriterOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0034 §4: EvidenceTableWriter, the write side of Vetoable's tables over plain System.Data.Common, writes exactly the rows the
/// EF Core store writes. The same writes go through both into two fresh databases and the tables are compared row by row; the
/// host's EF Core store then reads, lists and verifies what the writer wrote as its own.
/// </summary>
[Collection("sqlite-db")]
public class EvidenceWriterOnEveryProvider(Databases dbs)
{
    /// <summary>One write of a suggestion: an insert (no expected version) or a transition from <see cref="Expected"/>.</summary>
    public sealed record Write(ChangeSet ChangeSet, long? Expected, AuditDraft Audit)
    {
        public IReadOnlyList<ChangeSetEvent> Events => [ChangeSetEvent.For(ChangeSet, Audit)];
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private static readonly Diff Proposed = new(
    [
        new EntityChange("Order", "1048", ChangeKind.Modified, [new FieldChange("Status", "Paid", "Refunded"), new FieldChange("RefundedTotal", "0", "86.4")]) { DisplayName = "Order 1048" },
        new EntityChange("OrderLine", "+1", ChangeKind.Added, [new FieldChange("Amount", null, "-86.4"), new FieldChange("Note", null, "it's \"broken\" | café 😀")]) { PlaceholderKey = true },
    ], [new PlannedEffect("email", "Tell the customer", "{\"to\":\"c@example.com\"}")]);

    private static readonly Diff Applied = Proposed with
    {
        Changes = [Proposed.Changes[0], Proposed.Changes[1] with { Key = "7", PlaceholderKey = false }],
    };

    /// <summary>Two suggestions: one proposed by an agent for Sam, approved and applied; one trial with instructions, rejected.</summary>
    public static IReadOnlyList<Write> Writes()
    {
        var sam = Principal.Human("sam").Via(Principal.Agent("agent:refunds"));
        var refund = new ChangeSet
        {
            Id = Guid.Parse("5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01"), Version = 1, Status = ChangeSetStatus.Pending, Author = sam, Initiator = InitiatorKind.Agent,
            Action = new ActionCall("refunds.issue", "sig1", "{\"orderId\":1048}", ActionCategory.Money), Diff = Proposed, Fingerprint = DiffFingerprint.Compute(Proposed),
            RequiredApprovals = 1, CreatedAtUtc = T0, ExpiresAtUtc = T0.AddDays(3), ModelHash = "model1",
        };
        var approval = new Approval("priya", Decision.Approve, T0.AddMinutes(5), "ok | \"fine\"") { Fingerprint = refund.Fingerprint };
        var approved = refund with { Version = 2, Status = ChangeSetStatus.Approved, Approvals = [approval], ApplyRequested = true };
        var applied = approved with { Version = 3, Status = ChangeSetStatus.Applied, AppliedDiff = Applied };

        var trial = refund with
        {
            Id = Guid.Parse("9d85c589-907e-4168-8b2f-d566d19da316"), Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human, Fingerprint = DiffFingerprint.Compute(Proposed),
            Origin = new ChangeSetOrigin { IsTrial = true, RunId = "run \"1\"", Instructions = [new InstructionRef("lesson", "refunds-v2", 3), new InstructionRef("Lesson", "REFUNDS-V2", 3), new InstructionRef("lesson", "has space", 1)] },
            CreatedAtUtc = T0.AddMinutes(1), ExpiresAtUtc = T0.AddDays(1),
        };
        var rejection = new Approval("marcus", Decision.Reject, T0.AddMinutes(9), "no") { Fingerprint = trial.Fingerprint };
        var rejected = trial with { Version = 2, Status = ChangeSetStatus.Rejected, Approvals = [rejection], StatusReason = "Rejected by marcus" };
        return
        [
            new(refund, null, new AuditDraft(refund.Id, "Proposed", sam.AuditId, refund.CreatedAtUtc, AuditPayload.Proposed(refund))),
            new(trial, null, new AuditDraft(trial.Id, "Proposed", "jordan", trial.CreatedAtUtc, AuditPayload.Proposed(trial))),
            new(approved, 1, new AuditDraft(refund.Id, "Approved", "priya", approval.AtUtc, AuditPayload.Decision(approval))),
            new(rejected, 1, new AuditDraft(trial.Id, "Rejected", "marcus", rejection.AtUtc, AuditPayload.Decision(rejection))),
            new(applied, 2, new AuditDraft(refund.Id, "Applied", "priya", T0.AddMinutes(10), AuditPayload.Applied(refund.Fingerprint, Applied))),
        ];
    }

    /// <summary>
    /// Times as a real adapter has them: fractions of a second down to the microsecond (the precision every time of a suggestion
    /// has: AuditDraft rounds its own down, and the host's clock gives no more), and offsets that are not UTC. Each database
    /// keeps a time its own way (text with the offset on SQLite, UTC on PostgreSQL, datetimeoffset on SQL Server), and the hash
    /// of an entry is over the time, so both stores must keep the same one. The suggestion's own times always carry an offset
    /// here; the entries' times do when <paramref name="entriesInUtc"/> is false (an entry's time is AtUtc by name, and the EF
    /// Core store on PostgreSQL refuses one that is not UTC; the writer turns it into UTC there).
    /// </summary>
    public static IReadOnlyList<Write> TimedWrites(bool entriesInUtc)
    {
        DateTimeOffset At(DateTimeOffset t) => entriesInUtc ? t.ToUniversalTime() : t;
        var created = new DateTimeOffset(2026, 12, 23, 23, 59, 59, TimeSpan.FromHours(5.5)).AddTicks(9_876_540);  // 18:29:59.987654 UTC
        var decided = new DateTimeOffset(2026, 12, 24, 1, 2, 3, TimeSpan.FromHours(-8)).AddTicks(10);              // the next day in UTC, one microsecond past the second
        var applied = new DateTimeOffset(2026, 12, 24, 9, 2, 3, TimeSpan.Zero).AddTicks(4_560_000);
        var first = Writes()[0].ChangeSet;
        var late = first with
        {
            Id = Guid.Parse("0b6f2a7c-4e01-4c7e-9d10-5f0c2b1e8a43"), CreatedAtUtc = created, ExpiresAtUtc = created.AddDays(3).AddTicks(70),
        };
        var approval = new Approval("priya", Decision.Approve, decided, null) { Fingerprint = late.Fingerprint };
        var approved = late with { Version = 2, Status = ChangeSetStatus.Approved, Approvals = [approval], ApplyRequested = true, NextAttemptAtUtc = decided.AddMinutes(1).AddTicks(30) };
        var done = approved with { Version = 3, Status = ChangeSetStatus.Applied, AppliedDiff = Applied, NextAttemptAtUtc = null };
        return
        [
            new(late, null, new AuditDraft(late.Id, "Proposed", late.Author.AuditId, At(created), AuditPayload.Proposed(late))),
            new(approved, 1, new AuditDraft(late.Id, "Approved", "priya", At(decided), AuditPayload.Decision(approval))),
            new(done, 2, new AuditDraft(late.Id, "Applied", "priya", At(applied.ToOffset(TimeSpan.FromHours(-3.5))), AuditPayload.Applied(late.Fingerprint, Applied))),
        ];
    }

    private static VetoableSqlDialect DialectOf(DbConnection c) => c.GetType().Name switch
    {
        "SqliteConnection" => VetoableSqlDialect.Sqlite,
        "NpgsqlConnection" => VetoableSqlDialect.PostgreSql,
        _ => VetoableSqlDialect.SqlServer,
    };

    /// <summary>A shop whose Vetoable tables exist, and a raw connection to its database: what an adapter outside EF Core has.</summary>
    private async Task<(Shop Shop, Func<DbConnection> Connect)> Fresh(Provider p)
    {
        var use = dbs.Fresh(p);
        var shop = new Shop(useDatabase: use);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // the host creates the tables
        return (shop, Databases.OtherConnection(use));
    }

    private static async Task<bool> WriteAsync(Func<DbConnection> connect, Write w, bool commit = true)
    {
        await using var c = connect();
        await c.OpenAsync();
        await using var t = await c.BeginTransactionAsync();
        var writer = new EvidenceTableWriter(DialectOf(c));
        await writer.RequireSchemaAsync(c, t);
        var ok = true;
        if (w.Expected is { } expected) ok = await writer.TryUpdateAsync(c, t, w.ChangeSet, expected, w.Audit, w.Events);
        else await writer.InsertAsync(c, t, w.ChangeSet, w.Audit, w.Events);
        if (commit) await t.CommitAsync(); else await t.RollbackAsync();
        return ok;
    }

    private static readonly (string Table, string[] Order, string[] Skip)[] Tables =
    [
        ("ChangeSets", ["Id"], []), ("ChangeSetRecords", ["ChangeSetId", "Entity", "Key"], ["Id"]), ("ChangeSetInstructions", ["ChangeSetId", "Source", "InstructionId", "Version"], []),
        ("Audit", ["Seq"], []), ("AuditHeads", ["ChainId"], []), ("Outbox", ["Position", "Id"], []),
    ];

    /// <summary>Every row of Vetoable's tables as text, in a fixed order (an identity the order of inserts decides is left out).</summary>
    private static async Task<List<string>> Dump(Func<DbConnection> connect)
    {
        await using var c = connect();
        await c.OpenAsync();
        var dialect = DialectOf(c);
        string Name(string n) => dialect == VetoableSqlDialect.SqlServer ? $"[{n}]" : $"\"{n}\"";
        var rows = new List<string>();
        foreach (var (table, order, skip) in Tables)
        {
            await using var cmd = c.CreateCommand();
            var name = dialect == VetoableSqlDialect.Sqlite ? Name(table) : $"{Name("vetoable")}.{Name(table)}";
            cmd.CommandText = $"SELECT * FROM {name} ORDER BY {string.Join(", ", order.Select(Name))}";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                rows.Add(table + ": " + string.Join(" | ", Enumerable.Range(0, r.FieldCount).Where(i => !skip.Contains(r.GetName(i)))
                    .Select(i => $"{r.GetName(i)}={(r.IsDBNull(i) ? "NULL" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))}")));
        }
        return rows;
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_writer_writes_the_rows_the_EF_Core_store_writes(Provider p)
    {
        var (byEf, efConnect) = await Fresh(p);
        var (byWriter, writerConnect) = await Fresh(p);
        await using (byEf)
        await using (byWriter)
        {
            var store = byEf.Services.GetRequiredService<IChangeSetStore>();
            foreach (var w in Writes())
            {
                if (w.Expected is { } expected) Assert.True(await store.TryUpdateAsync(w.ChangeSet, expected, w.Audit, w.Events, default));
                else await store.InsertAsync(w.ChangeSet, w.Audit, w.Events, default);
                Assert.True(await WriteAsync(writerConnect, w));
            }
            var (ef, writer) = (await Dump(efConnect), await Dump(writerConnect));
            Assert.Equal(5, ef.Count(r => r.StartsWith("Audit: ", StringComparison.Ordinal)));
            Assert.Equal(ef, writer);
            Assert.Contains(writer, r => r.StartsWith("Outbox: ", StringComparison.Ordinal) && r.Contains("Kind=email", StringComparison.Ordinal));
            Assert.Single(writer, r => r.StartsWith("ChangeSetInstructions: ", StringComparison.Ordinal)); // two spellings of one instruction, and one that cannot be indexed
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Times_with_fractions_of_a_second_and_an_offset_are_stored_as_the_EF_Core_store_stores_them(Provider p)
    {
        // Entries in UTC on every database; entries with an offset too where the EF Core store takes them (not on PostgreSQL).
        foreach (var entriesInUtc in p == Provider.Postgres ? new[] { true } : [true, false])
        {
            var (byEf, efConnect) = await Fresh(p);
            var (byWriter, writerConnect) = await Fresh(p);
            await using (byEf)
            await using (byWriter)
            {
                var store = byEf.Services.GetRequiredService<IChangeSetStore>();
                foreach (var w in TimedWrites(entriesInUtc))
                {
                    if (w.Expected is { } expected) Assert.True(await store.TryUpdateAsync(w.ChangeSet, expected, w.Audit, w.Events, default));
                    else await store.InsertAsync(w.ChangeSet, w.Audit, w.Events, default);
                    Assert.True(await WriteAsync(writerConnect, w));
                    Assert.Equal(await Dump(efConnect), await Dump(writerConnect)); // after every write: the due time of the approved one too
                }
            }
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Times_the_writer_stored_are_the_times_the_host_reads_and_its_verify_finds_nothing(Provider p)
    {
        foreach (var entriesInUtc in new[] { true, false })
        {
            var (shop, connect) = await Fresh(p);
            await using (shop)
            {
                var writes = TimedWrites(entriesInUtc);
                foreach (var w in writes) Assert.True(await WriteAsync(connect, w));
                var host = shop.Services.GetRequiredService<IChangeSetStore>();
                var read = await host.GetAsync(writes[0].ChangeSet.Id, default);
                Assert.Equal(writes[0].ChangeSet.CreatedAtUtc.UtcTicks, read!.CreatedAtUtc.UtcTicks);
                Assert.Equal(writes[1].ChangeSet.Approvals[0].AtUtc.UtcTicks, read.Approvals[0].AtUtc.UtcTicks);
                var verify = await AuditVerifier.VerifyAsync(host, read, default);
                Assert.True(verify.Intact, string.Join("\n", verify.Problems.Select(x => x.Text)));
                Assert.Equal(writes.Select(w => w.Audit.AtUtc.UtcTicks), (await host.GetAuditAsync(read.Id, default)).Select(e => e.AtUtc.UtcTicks));
                Assert.Equal(9_876_540, writes[0].Audit.AtUtc.UtcTicks % TimeSpan.TicksPerSecond); // the fraction was really there
            }
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task What_the_writer_wrote_the_host_reads_lists_and_verifies_as_its_own(Provider p)
    {
        var (shop, connect) = await Fresh(p);
        await using (shop)
        {
            foreach (var w in Writes()) Assert.True(await WriteAsync(connect, w));
            var store = shop.Services.GetRequiredService<IChangeSetStore>();
            foreach (var last in Writes().GroupBy(w => w.ChangeSet.Id).Select(g => g.Last().ChangeSet))
            {
                var read = await store.GetAsync(last.Id, default);
                Assert.NotNull(read);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(last), System.Text.Json.JsonSerializer.Serialize(read));
                var verify = await AuditVerifier.VerifyAsync(store, read, default);
                Assert.True(verify.Intact, string.Join("\n", verify.Problems.Select(x => x.Text)));
                Assert.Equal(read.Version, (await store.GetEventsAsync(read.Id, 0, default)).Count);
            }
            var applied = Writes()[^1].ChangeSet;
            Assert.Equal(applied.Id, Assert.Single(await store.ListPageAsync(new ChangeSetPageQuery([ChangeSetStatus.Applied], 10, Record: new RecordRef("OrderLine", "7")), default)).Id);
            var byInstruction = await ChangeSetPages.ListPageAsync(store, new ChangeSetPageQuery([ChangeSetStatus.Rejected], 10, InstructionSource: "LESSON", InstructionId: "refunds-v2"), default);
            Assert.Equal(Writes()[1].ChangeSet.Id, Assert.Single(byInstruction).Id);
            var head = await ((IAuditChainHeads)store).GetChainHeadAsync(applied.Id, default);
            Assert.Equal(3, head!.Entries);
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_lost_race_and_a_rollback_write_nothing_and_an_origin_never_changes(Provider p)
    {
        var (shop, connect) = await Fresh(p);
        await using (shop)
        {
            var writes = Writes();
            foreach (var w in writes.Take(3)) Assert.True(await WriteAsync(connect, w));
            var before = await Dump(connect);

            Assert.False(await WriteAsync(connect, writes[2])); // from version 1 again: another writer already moved it
            Assert.True(await WriteAsync(connect, writes[4], commit: false)); // the apply's transaction rolled back (a fault before the commit)
            await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(connect, writes[3] with { ChangeSet = writes[3].ChangeSet with { Origin = ChangeSetOrigin.None } }));
            Assert.Equal(before, await Dump(connect));
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_writer_refuses_tables_at_another_schema_version(Provider p)
    {
        var (shop, connect) = await Fresh(p);
        await using (shop)
        {
            await using var c = connect();
            await c.OpenAsync();
            var writer = new EvidenceTableWriter(DialectOf(c));
            Assert.Equal(EvidenceTableWriter.SchemaVersion, await writer.ReadSchemaVersionAsync(c, null));
            Assert.Equal(VetoableSchemaRow.Current, EvidenceTableWriter.SchemaVersion);
            await using (var bump = c.CreateCommand())
            {
                bump.CommandText = DialectOf(c) switch
                {
                    VetoableSqlDialect.Sqlite => "UPDATE \"Schema\" SET \"Version\" = 9",
                    VetoableSqlDialect.SqlServer => "UPDATE [vetoable].[Schema] SET [Version] = 9",
                    _ => "UPDATE \"vetoable\".\"Schema\" SET \"Version\" = 9",
                };
                await bump.ExecuteNonQueryAsync();
            }
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => writer.RequireSchemaAsync(c, null));
            Assert.Contains("schema 9", refused.Message, StringComparison.Ordinal);
        }
    }
}
