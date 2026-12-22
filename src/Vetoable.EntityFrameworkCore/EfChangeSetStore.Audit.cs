using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Reads of the audit log: the whole log, one chain, a page with filters, the head (ADR 0016 §4).</summary>
internal sealed partial class EfChangeSetStore<TContext>
{
    private string? _sourceId;

    /// <summary>The provider, the database and Vetoable's schema: two stores over one database read one log (ADR 0017 §8).</summary>
    public string SourceId => _sourceId ??= ReadSourceId();

    private string ReadSourceId()
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>().Database;
        var connection = db.GetDbConnection(); // its names only: never the connection string (it may hold a password)
        return $"ef:{db.ProviderName}|{connection.DataSource}|{connection.Database}|{VetoableModelBuilderExtensions.Schema}";
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<AuditRow>().AsNoTracking().OrderBy(a => a.Seq).ToListAsync(ct);
        return rows.Select(Entry).ToList();
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(Guid changeSetId, CancellationToken ct)
    {
        // Inside an apply (the suggestion is compared with its chain before it is written, ADR 0029 §9): through the apply's transaction.
        if (AmbientApply.Context is { } applying)
            return (await applying.Set<AuditRow>().AsNoTracking().Where(a => a.ChangeSetId == changeSetId).OrderBy(a => a.Seq).ToListAsync(ct)).Select(Entry).ToList();
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<AuditRow>().AsNoTracking().Where(a => a.ChangeSetId == changeSetId).OrderBy(a => a.Seq).ToListAsync(ct);
        return rows.Select(Entry).ToList();
    }

    public async Task<long> GetAuditHeadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        return await ctx.Set<AuditRow>().AsNoTracking().MaxAsync(a => (long?)a.Seq, ct) ?? 0;
    }

    /// <summary>
    /// By the primary key from <paramref name="afterSeq"/>; the version is the entry's place among its ChangeSet's entries (index
    /// on ChangeSetId). Uncommitted entries are not read: a hole until they commit (ADR 0017 §2).
    /// </summary>
    public async Task<IReadOnlyList<AuditPosition>> GetAuditAfterAsync(long afterSeq, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var audit = ctx.Set<AuditRow>().AsNoTracking();
        var rows = await audit.Where(a => a.Seq > afterSeq).OrderBy(a => a.Seq).Take(limit)
            .Select(a => new { a.Seq, a.ChangeSetId, a.Event, a.AtUtc, Version = audit.LongCount(b => b.ChangeSetId == a.ChangeSetId && b.Seq <= a.Seq && b.Event != QuestionAudit.Asked && b.Event != QuestionAudit.Answered && !b.Event.Contains(".")) })
            .ToListAsync(ct);
        return rows.Select(r => new AuditPosition(r.Seq, r.ChangeSetId, r.Event, r.Version, r.AtUtc)).ToList();
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditPageAsync(AuditPageQuery q, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = ctx.Set<AuditRow>().AsNoTracking().Where(a => a.Seq > q.AfterSeq);
        if (q.UpToSeq is { } up) rows = rows.Where(a => a.Seq <= up);
        if (q.ChangeSetId is { } id) rows = rows.Where(a => a.ChangeSetId == id);
        if (q.Record is { } record)
        {
            var (entity, key) = (record.Entity, record.Key);
            rows = rows.Where(a => ctx.Set<ChangeSetRecordRow>().Any(x => x.ChangeSetId == a.ChangeSetId && x.Entity == entity && x.Key == key));
        }
        if (q.ActorId is { } actor)
        {
            var via = actor + " via ";
            rows = rows.Where(a => a.ActorId == actor || a.ActorId.StartsWith(via));
        }
        if (q.FromUtc is { } from) { var t = from.UtcTicks; rows = rows.Where(a => a.AtTicks >= t); }
        if (q.ToUtc is { } to) { var t = to.UtcTicks; rows = rows.Where(a => a.AtTicks < t); }
        var page = await rows.OrderBy(a => a.Seq).Take(q.Limit).ToListAsync(ct);
        return page.Select(Entry).ToList();
    }

    private static AuditEntry Entry(AuditRow r) => new(r.Seq, r.ChangeSetId, r.Event, r.ActorId, r.AtUtc, r.PayloadJson, r.PrevHash, r.Hash) { HashVersion = r.HashVersion };
}
