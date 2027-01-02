using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Vetoable.EvidenceSql;

namespace Vetoable;

/// <summary>
/// The write side of Vetoable's tables (schema <see cref="SchemaVersion"/>) over plain System.Data.Common, for an adapter that does
/// not run on EF Core (ADR 0034 §4): a new suggestion with its Proposed entry, and every later transition as a compare-and-swap on
/// its version, each with its audit entry (the chain's head counted in SQL, the hash over the Seq the database gave), the record
/// and instruction index, and the outbox rows. It writes exactly the rows the EF Core store writes, so the host's store reads them,
/// lists them and verifies them as its own.
/// <para>
/// Every write runs on the connection and in the transaction the caller gives, and commits nothing: at apply that is the
/// transaction of the app's own data change, so the data, the Applied entry and the outbox rows commit together or not at all.
/// It does not create or upgrade the tables (the host does, ADR 0025) and refuses a schema it was not written for.
/// </para>
/// <para>
/// Every write needs an open transaction of the connection it is given, and is refused without one (<see cref="ArgumentException"/>).
/// Times are whole microseconds, as everywhere in Vetoable (<see cref="AuditDraft"/> rounds its own down).
/// </para>
/// <para>
/// Limit: the writer enforces no rule of the lifecycle. It checks only that its arguments belong together (the entry and the
/// events are this suggestion's, an insert is version 1, a transition is one version on). It does not check that the status may
/// change that way, that the approvals are enough, that the suggestion has not expired or that the fingerprint still matches:
/// the host's ChangeSetService does, and its check before an apply does not run here. Call it only for what the host approved.
/// </para>
/// <para>
/// Limit (preview): the writer has no apply claim (ADR 0032). A suggestion applied through it must be applied by one process
/// only: the writer does not take a claim and does not look at one the host's runner holds, and its write ends such a claim. If
/// two processes apply the same suggestion at once, one records Applied; the other gets false from <see cref="TryUpdateAsync"/>
/// and must roll back its transaction, which undoes its data change only if the data was changed in that transaction. An
/// approved suggestion with apply requested is written as due for the host's background apply, as the host's store writes it:
/// nothing in the tables keeps the host from applying what an adapter applies, so the host must be set not to.
/// </para>
/// </summary>
public sealed class EvidenceTableWriter(VetoableSqlDialect dialect)
{
    /// <summary>The version of Vetoable's tables this writer writes (the host's <c>VetoableSchemaRow.Current</c>).</summary>
    public const int SchemaVersion = 8;

    private readonly EvidenceSql _sql = new(dialect);

    /// <summary>Enums as names, as the EF Core store writes the suggestion's JSON: reordering an enum never changes a stored suggestion.</summary>
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private static readonly string[] Copies = ["Version", "Status", "Json", "CreatedAtTicks", "ExpiresAtTicks", "ApplyDueAtTicks", "AuthorId", "AuthorKind", "AgentId", "ActionName", "IsTrial"];

    public VetoableSqlDialect Dialect => _sql.Dialect;

    /// <summary>The version the tables are stamped with; null when there is no stamp.</summary>
    public async Task<int?> ReadSchemaVersionAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct = default) =>
        await DbCommands.ScalarAsync(connection, transaction, $"SELECT {_sql.Name("Version")} FROM {_sql.Table("Schema")} WHERE {_sql.Name("Id")} = 1", ct).ConfigureAwait(false)
            is { } v ? Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>Throws <see cref="InvalidOperationException"/> unless the tables are at <see cref="SchemaVersion"/>: an older or newer shape is never written.</summary>
    public async Task RequireSchemaAsync(DbConnection connection, DbTransaction? transaction, CancellationToken ct = default)
    {
        var found = await ReadSchemaVersionAsync(connection, transaction, ct).ConfigureAwait(false);
        if (found != SchemaVersion)
            throw new InvalidOperationException($"Vetoable's tables are at schema {found?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; this writer writes schema {SchemaVersion}. Start the host's Vetoable on this database to create or upgrade them.");
    }

    /// <summary>
    /// A new suggestion: its row, its records and instructions, the audit entry (its Proposed entry) and the outbox rows of
    /// <paramref name="events"/> (normally <c>ChangeSetEvent.For(changeSet, audit)</c>).
    /// </summary>
    /// <exception cref="ArgumentException">No open transaction of this connection; the suggestion is not version 1; the entry or an event is another suggestion's.</exception>
    public async Task InsertAsync(DbConnection connection, DbTransaction transaction, ChangeSet changeSet, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct = default)
    {
        RequireWrite(connection, transaction, changeSet, nameof(changeSet), audit, events);
        if (changeSet.Version != 1) throw new ArgumentException($"A new suggestion is version 1; this one is version {changeSet.Version}.", nameof(changeSet));
        var columns = new[] { "Id" }.Concat(Copies).ToArray();
        await DbCommands.ExecAsync(connection, transaction, _sql.Insert("ChangeSets", columns), ct, Row(changeSet).Prepend(("Id", _sql.Id(changeSet.Id))).ToArray()).ConfigureAwait(false);
        foreach (var r in RecordRef.Of(changeSet))
            await DbCommands.ExecAsync(connection, transaction, _sql.Insert("ChangeSetRecords", ["ChangeSetId", "Entity", "Key"]), ct,
                ("ChangeSetId", _sql.Id(changeSet.Id)), ("Entity", Text(r.Entity)), ("Key", Text(r.Key))).ConfigureAwait(false);
        foreach (var (source, id, version) in Instructions(changeSet))
            await DbCommands.ExecAsync(connection, transaction, _sql.Insert("ChangeSetInstructions", ["ChangeSetId", "Source", "InstructionId", "Version"]), ct,
                ("ChangeSetId", _sql.Id(changeSet.Id)), ("Source", Text(source)), ("InstructionId", Text(id)), ("Version", Int(version))).ConfigureAwait(false);
        await AppendAuditAsync(connection, transaction, audit, ct).ConfigureAwait(false);
        await AddEventsAsync(connection, transaction, changeSet.Id, events, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A transition: <paramref name="next"/> replaces the stored suggestion only if it is still at <paramref name="expectedVersion"/>.
    /// False, and nothing written, when it is not (another writer won): the caller reads it again. With it, in the same
    /// transaction, the audit entry, the records of an applied diff, the outbox rows of its effects when it becomes Applied, and
    /// the outbox rows of <paramref name="events"/>. A change to its origin is refused (<see cref="ChangeSetOrigin.UnchangeableText"/>).
    /// </summary>
    /// <exception cref="ArgumentException">No open transaction of this connection; <paramref name="next"/> is not version <paramref name="expectedVersion"/> + 1; the entry or an event is another suggestion's.</exception>
    public async Task<bool> TryUpdateAsync(DbConnection connection, DbTransaction transaction, ChangeSet next, long expectedVersion, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct = default)
    {
        RequireWrite(connection, transaction, next, nameof(next), audit, events);
        if (next.Version != expectedVersion + 1)
            throw new ArgumentException($"A transition moves a suggestion one version on: from {expectedVersion} to {expectedVersion + 1}, not to {next.Version}.", nameof(next));
        var (stored, status) = await ReadAsync(connection, transaction, next.Id, expectedVersion, ct).ConfigureAwait(false);
        if (stored is null) return false;
        if (!ChangeSetOrigin.Same(stored.Origin, next.Origin)) throw new InvalidOperationException(ChangeSetOrigin.UnchangeableText);
        var becomesApplied = next.Status == ChangeSetStatus.Applied && status != nameof(ChangeSetStatus.Applied); // not a mark on an applied one

        var set = string.Join(",", Copies.Select(c => $"{_sql.Name(c)}=@{c}"));
        var sql = $"UPDATE {_sql.Table("ChangeSets")} SET {set} WHERE {_sql.Name("Id")}=@Id AND {_sql.Name("Version")}=@Expected";
        // The rows this statement itself changed: on SQL Server a trigger of the host's adds its own rows to what ExecuteNonQuery returns.
        var changed = await DbCommands.CountedAsync(connection, transaction, _sql, sql, ct, Row(next).Concat([("Id", _sql.Id(next.Id)), ("Expected", Long(expectedVersion))]).ToArray()).ConfigureAwait(false);
        if (changed != 1) return false;

        await AppendAuditAsync(connection, transaction, audit, ct).ConfigureAwait(false);
        if (next.AppliedDiff is not null) await IndexNewRecordsAsync(connection, transaction, next, ct).ConfigureAwait(false);
        if (becomesApplied)
        {
            var effects = (next.AppliedDiff ?? next.Diff).Effects;
            for (var i = 0; i < effects.Count; i++)
                await OutboxAsync(connection, transaction, $"{next.Id:N}:{i}", next.Id, effects[i].Kind, effects[i].Description, effects[i].PayloadJson, next.Version, next.Version * Positions + 1 + i, ct).ConfigureAwait(false);
        }
        await AddEventsAsync(connection, transaction, next.Id, events, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// What every write needs before its first statement: an open transaction of this connection (a write without one would
    /// commit statement by statement, and half a write could stay), and an entry and events that are this suggestion's.
    /// </summary>
    private static void RequireWrite(DbConnection connection, DbTransaction transaction, ChangeSet changeSet, string changeSetName, AuditDraft audit, IReadOnlyList<ChangeSetEvent> events)
    {
        if (connection is null) throw new ArgumentNullException(nameof(connection));
        if (transaction is null) throw new ArgumentNullException(nameof(transaction), "The writer writes only inside a transaction: begin one on this connection and pass it.");
        if (changeSet is null) throw new ArgumentNullException(changeSetName);
        if (audit is null) throw new ArgumentNullException(nameof(audit));
        if (events is null) throw new ArgumentNullException(nameof(events));
        if (transaction.Connection is null) throw new ArgumentException("The transaction is finished (committed, rolled back or disposed): the writer writes only inside an open transaction.", nameof(transaction));
        if (!ReferenceEquals(transaction.Connection, connection)) throw new ArgumentException("The transaction belongs to another connection: pass the connection it was begun on.", nameof(transaction));
        if (connection.State != System.Data.ConnectionState.Open) throw new ArgumentException("The connection is not open.", nameof(connection));
        if (audit.ChangeSetId != changeSet.Id) throw new ArgumentException($"The audit entry is for suggestion {audit.ChangeSetId}, not for {changeSet.Id}.", nameof(audit));
        if (events.FirstOrDefault(e => e is null || e.Subject != changeSet.Id) is { } foreign)
            throw new ArgumentException($"An event is for suggestion {foreign.Subject}, not for {changeSet.Id}.", nameof(events));
        if (events.Any(e => e is null)) throw new ArgumentException("An event is null.", nameof(events));
    }

    /// <summary>Delivery order within a suggestion: version × this, the event first, then its effects (the EF Core store's <c>OutboxRow.PositionsPerVersion</c>).</summary>
    private const long Positions = 1_000_000;

    private async Task<(ChangeSet? Stored, string? Status)> ReadAsync(DbConnection c, DbTransaction t, Guid id, long expectedVersion, CancellationToken ct)
    {
        using var cmd = DbCommands.Command(c, t, $"SELECT {_sql.Names("Version", "Status", "Json")} FROM {_sql.Table("ChangeSets")} WHERE {_sql.Name("Id")}=@Id", [("Id", _sql.Id(id))]);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) || reader.GetInt64(0) != expectedVersion) return (null, null);
        return (JsonSerializer.Deserialize<ChangeSet>(reader.GetString(2), Json), reader.GetString(1));
    }

    /// <summary>The columns beside the stored suggestion: what lists, the sweeper and the review record read (EF Core's <c>ChangeSetRow.Fill</c>).</summary>
    private static IEnumerable<(string, (object, System.Data.DbType))> Row(ChangeSet cs) =>
    [
        ("Version", Long(cs.Version)), ("Status", Text(cs.Status.ToString())), ("Json", Text(JsonSerializer.Serialize(cs, Json))),
        ("CreatedAtTicks", Long(cs.CreatedAtUtc.UtcTicks)), ("ExpiresAtTicks", Long(cs.ExpiresAtUtc.UtcTicks)),
        // Null: nothing applies it on its own; 0 or more: the sweeper applies it from then. A write of a new version ends any claim.
        ("ApplyDueAtTicks", Long(cs is { Status: ChangeSetStatus.Approved, ApplyRequested: true } ? cs.NextAttemptAtUtc?.UtcTicks ?? 0 : null)),
        ("AuthorId", Text(cs.Author.Subject.Id)), ("AuthorKind", Text(cs.Author.Subject.Kind.ToString())), ("AgentId", Text(cs.Author.ActingAgent?.Id)),
        ("ActionName", Text(cs.Action.ActionName)), ("IsTrial", Flag(cs.IsTrial)),
    ];

    /// <summary>The instruction index: lower case, once per (source, id, version), only the indexable ones (ADR 0026 point 31).</summary>
    private static IEnumerable<(string Source, string Id, int Version)> Instructions(ChangeSet cs) =>
        (cs.Origin.Instructions ?? []).Where(i => ChangeSetPageQuery.IsIndexable(i.Source, i.Id))
            .Select(i => (ChangeSetPageQuery.Canonical(i.Source), ChangeSetPageQuery.Canonical(i.Id), i.Version)).Distinct();

    /// <summary>The records of an applied diff that the index does not have yet (real keys arrive with the apply).</summary>
    private async Task IndexNewRecordsAsync(DbConnection c, DbTransaction t, ChangeSet cs, CancellationToken ct)
    {
        var (records, id, entity, key) = (_sql.Table("ChangeSetRecords"), _sql.Name("ChangeSetId"), _sql.Name("Entity"), _sql.Name("Key"));
        var sql = $"INSERT INTO {records} ({id},{entity},{key}) SELECT @ChangeSetId,@Entity,@Key WHERE NOT EXISTS (SELECT 1 FROM {records} WHERE {id}=@ChangeSetId AND {entity}=@Entity AND {key}=@Key)";
        foreach (var r in RecordRef.Of(cs))
            await DbCommands.ExecAsync(c, t, sql, ct, ("ChangeSetId", _sql.Id(cs.Id)), ("Entity", Text(r.Entity)), ("Key", Text(r.Key))).ConfigureAwait(false);
    }

    /// <summary>
    /// The head first (its row lock makes appends to one chain take turns), then the entry, then its hash over the Seq the database
    /// gave and the entry before it in the chain, then the head ends at this entry. The suggestion's own row was written before.
    /// </summary>
    private async Task AppendAuditAsync(DbConnection c, DbTransaction t, AuditDraft d, CancellationToken ct)
    {
        var chain = _sql.Id(d.ChangeSetId);
        await DbCommands.ExecAsync(c, t, _sql.CountInHead(), ct, ("chain", chain)).ConfigureAwait(false);
        var insert = _sql.InsertReturning("Audit", "Seq", ["ChangeSetId", "Event", "ActorId", "AtUtc", "AtTicks", "PayloadJson", "PrevHash", "Hash", "HashVersion"]);
        var made = await DbCommands.ScalarAsync(c, t, insert, ct, ("ChangeSetId", chain), ("Event", Text(d.Event)), ("ActorId", Text(d.ActorId)),
            ("AtUtc", _sql.Time(d.AtUtc)), ("AtTicks", Long(d.AtUtc.UtcTicks)), ("PayloadJson", Text(d.PayloadJson)), ("PrevHash", Text("")), ("Hash", Text("")),
            ("HashVersion", Int(AuditChain.Current))).ConfigureAwait(false);
        // Never 0 for "not told": the hash is over the Seq, so an entry hashed with a Seq the database did not give would not verify.
        var seq = made is null
            ? throw new InvalidOperationException("The database did not say which Seq it gave the audit entry (on SQL Server: SCOPE_IDENTITY() was null, as under an INSTEAD OF trigger on the Audit table). Nothing can be hashed without it; roll the transaction back.")
            : Convert.ToInt64(made, System.Globalization.CultureInfo.InvariantCulture);
        var prev = await DbCommands.ScalarAsync(c, t, _sql.Newest("Hash", "Audit", $"{_sql.Name("ChangeSetId")}=@ChangeSetId AND {_sql.Name("Seq")}<@Seq", "Seq"), ct,
            ("ChangeSetId", chain), ("Seq", Long(seq))).ConfigureAwait(false) as string ?? AuditChain.Genesis;
        await DbCommands.ExecAsync(c, t, $"UPDATE {_sql.Table("Audit")} SET {_sql.Name("PrevHash")}=@PrevHash,{_sql.Name("Hash")}=@Hash WHERE {_sql.Name("Seq")}=@Seq", ct,
            ("PrevHash", Text(prev)), ("Hash", Text(AuditChain.Hash(AuditChain.Current, prev, seq, d))), ("Seq", Long(seq))).ConfigureAwait(false);
        await DbCommands.ExecAsync(c, t, $"UPDATE {_sql.Table("AuditHeads")} SET {_sql.Name("LastSeq")}=@Seq WHERE {_sql.Name("ChainId")}=@chain", ct,
            ("Seq", Long(seq)), ("chain", chain)).ConfigureAwait(false);
    }

    /// <summary>Events go to the outbox with the suggestion's write (ADR 0005 §1): id "{changeSetId}:{version}", position version × 1 000 000.</summary>
    private async Task AddEventsAsync(DbConnection c, DbTransaction t, Guid changeSetId, IReadOnlyList<ChangeSetEvent> events, CancellationToken ct)
    {
        foreach (var e in events)
            await OutboxAsync(c, t, e.Id, changeSetId, "event", e.Type, e.ToCloudEvent(), e.Version, e.Version * Positions, ct).ConfigureAwait(false);
    }

    private Task OutboxAsync(DbConnection c, DbTransaction t, string id, Guid changeSetId, string kind, string description, string payload, long version, long position, CancellationToken ct) =>
        DbCommands.ExecAsync(c, t, _sql.Insert("Outbox", ["Id", "ChangeSetId", "Kind", "Description", "PayloadJson", "Version", "Position", "State", "Attempts"]), ct,
            ("Id", Text(id)), ("ChangeSetId", _sql.Id(changeSetId)), ("Kind", Text(kind)), ("Description", Text(description)), ("PayloadJson", Text(payload)),
            ("Version", Long(version)), ("Position", Long(position)), ("State", Text("Pending")), ("Attempts", Int(0)));
}
