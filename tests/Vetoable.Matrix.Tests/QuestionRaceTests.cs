using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>Just before a question's lock on the change's row, runs a decision on another connection: the race, made sure.</summary>
public sealed class DecideFirst : DbCommandInterceptor
{
    public Func<Task>? Next;
    private void Maybe(DbCommand c)
    {
        if (c.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && c.CommandText.Contains("ChangeSets", StringComparison.Ordinal)
            && Interlocked.Exchange(ref Next, null) is { } decide)
            decide().GetAwaiter().GetResult(); // committed before this UPDATE runs: "where version = v" now finds no row
    }
    public override InterceptionResult<int> NonQueryExecuting(DbCommand c, CommandEventData e, InterceptionResult<int> r) { Maybe(c); return r; }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) { Maybe(c); return r; }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Maybe(c); return ValueTask.FromResult(r); }
}

/// <summary>ADR 0023 on the servers: a question loses the race for the row to a decision and tries again; apply still applies.</summary>
[Collection("db")]
public class QuestionRaceTests(Databases dbs)
{
    public static TheoryData<Provider> Servers => new() { Provider.Postgres, Provider.SqlServer };
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    private static (Question Q, AuditDraft A) Ask(ChangeSet cs, string who)
    {
        var q = new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = who, AskedAtUtc = DateTimeOffset.UtcNow, StatusAtAsk = cs.Status, Text = "why?" };
        return (q, new AuditDraft(cs.Id, QuestionAudit.Asked, who, q.AskedAtUtc, $"{{\"questionId\":\"{q.Id}\"}}"));
    }

    [Theory, MemberData(nameof(Servers))]
    public async Task A_question_and_its_answer_that_lose_the_row_to_a_decision_are_written_on_the_next_try(Provider p)
    {
        var race = new DecideFirst();
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), interceptor: race);
        var store = shop.Services.GetRequiredService<IQuestionStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Jordan, InitiatorKind.Human);
        race.Next = () => shop.Vetoable.ApproveAsync(cs.Id, Priya); // version 1 → 2 between the question's read and its lock
        var (q, a) = Ask(cs, "marcus");
        var (asked, inserted) = await store.AskAsync(q, a, default);
        Assert.True(inserted);
        race.Next = () => shop.Vetoable.RejectAsync(cs.Id, Marcus, "no"); // 2 → 3 between the answer's read and its lock
        var landed = new AuditDraft(cs.Id, QuestionAudit.Answered, "marcus", DateTimeOffset.UtcNow, "{}");
        Assert.True(await store.AnswerAsync(asked with { AnswerText = "Because." }, landed, default)); // the finished answer is kept
        Assert.Null(race.Next); // both races really happened
        Assert.Equal("Because.", (await store.GetAsync(q.Id, default))!.AnswerText);
        var changes = shop.Services.GetRequiredService<IChangeSetStore>();
        var now = (await changes.GetAsync(cs.Id, default))!;
        Assert.Equal((ChangeSetStatus.Rejected, 3L), (now.Status, now.Version));
        var chain = await changes.GetAuditAsync(cs.Id, default);
        Assert.Equal(["Proposed", "ApprovalAdded", "Asked", "Rejected", "Answered"], chain.Select(e => e.Event));
        Assert.True(AuditVerifier.Verify(now, chain).Intact);
    }

    [Theory, MemberData(nameof(Servers))]
    public async Task Questions_during_an_apply_leave_it_applied_and_one_chain(Provider p)
    {
        for (var round = 0; round < 3; round++)
        {
            await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
            var store = shop.Services.GetRequiredService<IQuestionStore>();
            var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Jordan, InitiatorKind.Human);
            await shop.Vetoable.ApproveAsync(cs.Id, Priya);
            cs = await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
            Assert.Equal(ChangeSetStatus.Approved, cs.Status);
            var asks = Enumerable.Range(0, 4).Select(i => Task.Run(async () => { var (q, a) = Ask(cs, $"p{i}"); await store.AskAsync(q, a, default); })).ToList();
            var applied = await shop.Vetoable.ApplyAsync(cs.Id, Priya); // 40001 / 3960 against a question: retried as transient
            await Task.WhenAll(asks);
            Assert.Equal(ChangeSetStatus.Applied, applied.Status);
            var changes = shop.Services.GetRequiredService<IChangeSetStore>();
            var chain = await changes.GetAuditAsync(cs.Id, default);
            Assert.True(AuditVerifier.Verify((await changes.GetAsync(cs.Id, default))!, chain).Intact);
            Assert.Equal(chain.Count, chain.Select(e => e.PrevHash).Distinct().Count());
            Assert.Equal(4, chain.Count(e => e.Event == QuestionAudit.Asked));
        }
    }
}
