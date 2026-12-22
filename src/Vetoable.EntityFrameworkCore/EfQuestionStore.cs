using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Questions in the app's database (ADR 0023): vetoable.Questions, one row per turn. A question and its Asked entry are one
/// transaction under the change set's row lock - the change set itself (status, version, approvals) is never changed.
/// </summary>
internal sealed class EfQuestionStore<TContext>(IServiceScopeFactory scopes, DirectEditWatch? directEdits = null) : IQuestionStore where TContext : DbContext
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The answer's data beside its text, as JSON: the model's own words ride here too, so the table keeps its columns.</summary>
    private sealed record Answer(IReadOnlyList<QuestionStep> Steps, IReadOnlyList<QuestionRead> Reads, IReadOnlyList<QuestionFact> Facts, string? ModelText = null);

    private EfChangeSetStore<TContext> Store() => new(scopes, directEdits);

    public async Task<(Question Question, bool Inserted)> AskAsync(Question question, AuditDraft asked, CancellationToken ct)
    {
        if (question.Text.Length > QuestionRow.MaxText) throw new VetoableException($"A question is at most {QuestionRow.MaxText} characters.");
        Question? stored = null;
        try
        {
            var inserted = await LockedAsync(async ctx =>
            {
                if (await ctx.Set<QuestionRow>().AsNoTracking().SingleOrDefaultAsync(q => q.Id == question.Id, ct) is { } known)
                {
                    stored = From(known);
                    return false; // the same client id: nothing more is written
                }
                var id = question.ChangeSetId;
                var change = await ctx.Set<ChangeSetRow>().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new VetoableException("There is no such change.");
                // The change set's row lock, its version unchanged: the chain's appends take turns (EfChangeSetStore.AppendAuditAsync).
                ctx.Entry(change).Property(r => r.Version).IsModified = true;
                await EfChangeSetStore<TContext>.AppendAuditAsync(ctx, asked, ct); // saves the lock first
                var seq = (await ctx.Set<QuestionRow>().Where(q => q.ChangeSetId == id).MaxAsync(q => (int?)q.Seq, ct) ?? 0) + 1; // read under the lock
                stored = question with { Seq = seq };
                ctx.Set<QuestionRow>().Add(new QuestionRow
                {
                    Id = question.Id, ChangeSetId = id, Seq = seq, AskedBy = question.AskedBy, AskedAtTicks = question.AskedAtUtc.UtcTicks,
                    StatusAtAsk = question.StatusAtAsk.ToString(), Text = question.Text,
                });
                await ctx.SaveChangesAsync(ct);
                return true;
            }, ct);
            return (stored!, inserted);
        }
        catch (DbUpdateException)
        {
            if (await GetAsync(question.Id, ct) is { } raced) return (raced, false); // the same id at the same moment: the other one won
            throw;
        }
    }

    public Task<bool> AnswerAsync(Question answered, AuditDraft audit, CancellationToken ct) =>
        LockedAsync(async ctx =>
        {
            var id = answered.Id;
            var row = await ctx.Set<QuestionRow>().SingleOrDefaultAsync(q => q.Id == id, ct);
            if (row is null || row.AnswerText is not null || row.AnswerError is not null) return false; // one answer only
            var change = await ctx.Set<ChangeSetRow>().SingleOrDefaultAsync(r => r.Id == row.ChangeSetId, ct);
            if (change is null) return false;
            ctx.Entry(change).Property(r => r.Version).IsModified = true; // the chain's lock, as for Asked
            await EfChangeSetStore<TContext>.AppendAuditAsync(ctx, audit, ct);
            (row.AnswerText, row.AnswerError, row.Model) = (answered.AnswerText, answered.AnswerError, answered.Model);
            row.AnswerJson = JsonSerializer.Serialize(new Answer(answered.Steps, answered.Reads, answered.Facts, answered.AnswerModelText), Json);
            await ctx.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<Question?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        return await ctx.Set<QuestionRow>().AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is { } row ? From(row) : null;
    }

    public async Task<IReadOnlyList<Question>> ListAsync(Guid changeSetId, int afterSeq, int limit, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var rows = await ctx.Set<QuestionRow>().AsNoTracking().Where(q => q.ChangeSetId == changeSetId && q.Seq > afterSeq)
            .OrderBy(q => q.Seq).Take(limit).ToListAsync(ct);
        return rows.Select(From).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> CountsAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct)
    {
        var ids = changeSetIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => (IReadOnlyDictionary<string, int>)new Dictionary<string, int>(StringComparer.Ordinal));
        if (ids.Count == 0) return result;
        await using var scope = scopes.CreateAsyncScope();
        var ctx = await Ctx(scope);
        var counts = await ctx.Set<QuestionRow>().AsNoTracking().Where(q => ids.Contains(q.ChangeSetId))
            .GroupBy(q => new { q.ChangeSetId, q.AskedBy }).Select(g => new { g.Key.ChangeSetId, g.Key.AskedBy, Count = g.Count() }).ToListAsync(ct);
        foreach (var byChange in counts.GroupBy(c => c.ChangeSetId))
            result[byChange.Key] = byChange.ToDictionary(c => c.AskedBy, c => c.Count, StringComparer.Ordinal);
        return result;
    }

    /// <summary>
    /// A write under the change set's row lock, retried when a decision moved the row between the read and the lock (the
    /// "where version = v" lost) or the database chose this transaction as a deadlock or serialization victim: each attempt
    /// reads again in a fresh transaction. A finished answer is never lost to such a race (no false "interrupted").
    /// </summary>
    private Task<bool> LockedAsync(Func<DbContext, Task<bool>> work, CancellationToken ct) =>
        RaceRetry.RunAsync(() => Store().WithContext(work, ct), ex => ex is DbUpdateConcurrencyException || TransientFailures.IsRaceLost(ex), ct);

    private static async Task<TContext> Ctx(AsyncServiceScope scope)
    {
        var ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        await VetoableTables.EnsureAsync(ctx);
        return ctx;
    }

    private static Question From(QuestionRow r)
    {
        var answer = r.AnswerJson is { } json ? JsonSerializer.Deserialize<Answer>(json, Json) : null;
        return new Question
        {
            Id = r.Id, ChangeSetId = r.ChangeSetId, Seq = r.Seq, AskedBy = r.AskedBy, AskedAtUtc = new DateTimeOffset(r.AskedAtTicks, TimeSpan.Zero),
            StatusAtAsk = Enum.Parse<ChangeSetStatus>(r.StatusAtAsk), Text = r.Text, AnswerText = r.AnswerText, AnswerError = r.AnswerError,
            Model = r.Model, Steps = answer?.Steps ?? [], Reads = answer?.Reads ?? [], Facts = answer?.Facts ?? [], AnswerModelText = answer?.ModelText,
        };
    }
}
