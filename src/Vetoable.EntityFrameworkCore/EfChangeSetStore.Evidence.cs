using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>What a verify asks of this store beyond the log itself (ADR 0029 §9): each chain's head, and the copies kept in columns.</summary>
internal sealed partial class EfChangeSetStore<TContext> : IAuditChainHeads, IStoredCopies, IInstructionIndex
{
    /// <summary>
    /// One more entry in the chain's head, before the entry itself is written: the count is incremented by the database (never read
    /// and written back), and the head's row stays locked until the transaction ends. So two appends to one chain take turns even
    /// when their caller locked nothing (a package's own subject): the count is right and the chain does not fork. A chain with no
    /// head yet (an older instance wrote it) starts from the entries it has. False: a provider Vetoable has no SQL for.
    /// </summary>
    private static async Task<bool> CountInHeadAsync(DbContext ctx, Guid chainId, CancellationToken ct)
    {
        if (SqlDialect.For(ctx) is not { } d) return false;
        var (heads, audit) = (d.Table(typeof(AuditHeadRow)), d.Table(typeof(AuditRow)));
        string C(string n) => d.Name(n);
        var insert = $"INSERT INTO {heads} ({C("ChainId")}, {C("Entries")}, {C("LastSeq")}) SELECT @chain, COUNT(*) + 1, 0 FROM {audit} WHERE {C("ChangeSetId")} = @chain";
        await SendAsync(ctx, d.Kind switch
        {
            // @rows is the count of THIS statement, read explicitly: a trigger of the host's on the head table adds its own rows to what ExecuteNonQuery returns.
            SqlKind.SqlServer => $"DECLARE @n int; UPDATE {heads} WITH (UPDLOCK, SERIALIZABLE) SET {C("Entries")} = {C("Entries")} + 1 WHERE {C("ChainId")} = @chain; SET @n = @@ROWCOUNT; IF @n = 0 BEGIN {insert}; SET @n = @@ROWCOUNT; END; SET @rows = @n;",
            SqlKind.Postgres => $"{insert.Replace($"INTO {heads} (", $"INTO {heads} AS h (")} ON CONFLICT ({C("ChainId")}) DO UPDATE SET {C("Entries")} = h.{C("Entries")} + 1",
            _ => $"{insert} ON CONFLICT ({C("ChainId")}) DO UPDATE SET {C("Entries")} = {C("Entries")} + 1",
        }, ct, ("@chain", chainId));
        return true;
    }

    /// <summary>
    /// The store's own statement, announced to the run's guard as exactly this text (inside a run nothing else raw is let through).
    /// Named parameters, so the text that reaches the database is the text announced.
    /// </summary>
    private static async Task SendAsync(DbContext ctx, string sql, CancellationToken ct, params (string Name, object Value)[] values)
    {
        using var maker = ctx.Database.GetDbConnection().CreateCommand();
        var parameters = values.Select(v => { var p = maker.CreateParameter(); (p.ParameterName, p.Value) = (v.Name, v.Value); return (object)p; }).ToArray();
        // SQL Server: the statement says its own count in @rows (SET @rows = @@ROWCOUNT), which a trigger's rows do not touch.
        var counted = sql.Contains("@rows", StringComparison.Ordinal) ? maker.CreateParameter() : null;
        if (counted is not null) { counted.ParameterName = "@rows"; counted.DbType = System.Data.DbType.Int32; counted.Direction = System.Data.ParameterDirection.Output; parameters = [.. parameters, counted]; }
        int rows;
        using (VetoableRun.AnnounceStoreCommand(sql)) rows = await ctx.Database.ExecuteSqlRawAsync(sql, parameters, ct);
        if (counted is not null) rows = counted.Value is int n ? n : 0;
        VetoableRun.NoteStoreRows(ctx, typeof(AuditHeadRow), rows); // the rows this statement itself changed: counted apart from the action's (ADR 0029 §9)
    }

    /// <summary>
    /// The head ends at this entry. Where the count was not made in SQL (<paramref name="counted"/> false: a provider Vetoable has
    /// no SQL for), it is made here through EF: read from the database now, never from what this context read earlier, and written
    /// with Entries as a concurrency token. A writer that lost the race changes no row and its save fails with
    /// DbUpdateConcurrencyException: its whole write is rolled back, and the count is never read by one writer and written over
    /// another's. What the caller then sees depends on the write. A transition of a suggestion (TryUpdateAsync) answers false, a lost
    /// race like any other, and the service reads again. Nothing retries the other two by itself: storing a take-back with the mark on
    /// its original (TryInsertWithAsync) and a package's own entry (EfAuditLog.AppendAsync) let the exception out, the request fails and
    /// whoever made it asks again. Those two meet it only on a chain that is not behind a suggestion's row lock, on such a provider.
    /// </summary>
    internal static async Task EndHeadAtAsync(DbContext ctx, Guid chainId, long seq, bool counted, CancellationToken ct)
    {
        if (counted && SqlDialect.For(ctx) is { } d)
            await SendAsync(ctx, $"UPDATE {d.Table(typeof(AuditHeadRow))} SET {d.Name("LastSeq")} = @seq WHERE {d.Name("ChainId")} = @chain" + (d.Kind == SqlKind.SqlServer ? "; SET @rows = @@ROWCOUNT" : ""), ct, ("@chain", chainId), ("@seq", seq));
        else if (await ctx.Set<AuditHeadRow>().FindAsync([chainId], ct) is { } head)
        {
            if (ctx.Entry(head).State == EntityState.Unchanged) await ctx.Entry(head).ReloadAsync(ct); // as the database has it now
            (head.Entries, head.LastSeq) = (head.Entries + 1, seq);
        }
        else ctx.Set<AuditHeadRow>().Add(new AuditHeadRow { ChainId = chainId, Entries = await ctx.Set<AuditRow>().LongCountAsync(a => a.ChangeSetId == chainId, ct), LastSeq = seq });
    }

    public async Task<AuditChainHead?> GetChainHeadAsync(Guid chainId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        return await ctx.Set<AuditHeadRow>().AsNoTracking().SingleOrDefaultAsync(h => h.ChainId == chainId, ct) is { } h ? new(h.ChainId, h.Entries, h.LastSeq) : null;
    }

    public async Task<IReadOnlyList<AuditChainHead>> GetChainHeadsAsync(long afterLastSeq, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<AuditHeadRow>().AsNoTracking().Where(h => h.LastSeq > afterLastSeq).OrderBy(h => h.LastSeq).Take(limit).ToListAsync(ct);
        return rows.Select(h => new AuditChainHead(h.ChainId, h.Entries, h.LastSeq)).ToList();
    }

    /// <summary>
    /// The columns beside the stored suggestion (they drive lists, the sweeper and the review record) and its rows in the record
    /// index must say what the suggestion itself says: each one that does not is named.
    /// </summary>
    public async Task<IReadOnlyList<StoredCopyProblem>> CheckCopiesAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<ChangeSetRow>().AsNoTracking().Where(r => changeSetIds.Contains(r.Id)).ToListAsync(ct);
        var indexed = (await ctx.Set<ChangeSetRecordRow>().AsNoTracking().Where(r => changeSetIds.Contains(r.ChangeSetId)).ToListAsync(ct)).ToLookup(r => r.ChangeSetId, r => new RecordRef(r.Entity, r.Key));
        var instructions = (await ctx.Set<ChangeSetInstructionRow>().AsNoTracking().Where(r => changeSetIds.Contains(r.ChangeSetId)).ToListAsync(ct))
            .ToLookup(r => r.ChangeSetId, r => new InstructionRef(r.Source, r.InstructionId, r.Version)); // stored lower case
        var problems = new List<StoredCopyProblem>();
        foreach (var row in rows)
        {
            var cs = FromRow(row);
            var said = new ChangeSetRow { Status = cs.Status.ToString(), Version = cs.Version }.Also(r => r.Fill(cs));
            void Same(string column, object? stored, object? expected) { if (!Equals(stored, expected)) problems.Add(new(row.Id, column)); }
            Same(nameof(row.Status), row.Status, said.Status);
            Same(nameof(row.Version), row.Version, said.Version);
            Same(nameof(row.AuthorId), row.AuthorId, said.AuthorId);
            Same(nameof(row.AuthorKind), row.AuthorKind, said.AuthorKind);
            Same(nameof(row.AgentId), row.AgentId, said.AgentId);
            Same(nameof(row.ActionName), row.ActionName, said.ActionName);
            Same(nameof(row.IsTrial), row.IsTrial, said.IsTrial);
            Same(nameof(row.CreatedAtTicks), row.CreatedAtTicks, said.CreatedAtTicks);
            Same(nameof(row.ExpiresAtTicks), row.ExpiresAtTicks, said.ExpiresAtTicks);
            // While a runner is applying an Approved suggestion the column holds its claim, not the schedule (ADR 0032): that is
            // not a copy that differs. A claim on anything that is not Approved is, and so is any other value.
            var held = row.ApplyDueAtTicks < 0 && cs.Status == ChangeSetStatus.Approved;
            if (!held) Same(nameof(row.ApplyDueAtTicks), row.ApplyDueAtTicks, said.ApplyDueAtTicks);
            if (!indexed[row.Id].ToHashSet().SetEquals(RecordRef.Of(cs))) problems.Add(new(row.Id, "the record index"));
            var keptInIndex = (cs.Origin.Instructions ?? []).Where(i => ChangeSetPageQuery.IsIndexable(i.Source, i.Id))
                .Select(i => new InstructionRef(ChangeSetPageQuery.Canonical(i.Source), ChangeSetPageQuery.Canonical(i.Id), i.Version)).ToHashSet();
            if (!instructions[row.Id].ToHashSet().SetEquals(keptInIndex)) problems.Add(new(row.Id, "the instruction index"));
        }
        return problems;
    }
}
