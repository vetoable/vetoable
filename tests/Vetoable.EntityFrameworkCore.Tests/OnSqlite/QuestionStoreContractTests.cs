// The SQLite cases of tests/Vetoable.Matrix.Tests/QuestionStoreContractTests.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>Fails the insert of a question row: the crash between the question and its Asked entry (ADR 0023 test 5).</summary>
public sealed class FailQuestionInsert : DbCommandInterceptor
{
    public bool On;
    private void Check(DbCommand c)
    {
        if (On && c.CommandText.Contains("Questions", StringComparison.Ordinal) && c.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("crash between the Asked entry and the question");
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Check(c); return base.ReaderExecutingAsync(c, e, r, ct); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Check(c); return base.NonQueryExecutingAsync(c, e, r, ct); }
}

/// <summary>ADR 0023: one contract for the question stores - memory and EF on three providers.</summary>
[Collection("sqlite-db")]
public class QuestionStoreContractTests(Databases dbs)
{
    public static IEnumerable<object[]> Stores() => [["memory"], .. Databases.Providers.Select(p => new object[] { p.ToString() })];

    private sealed record Rig(IChangeSetStore Changes, IQuestionStore Questions, FailQuestionInsert Crash, IAsyncDisposable Life);

    private Rig Make(string kind)
    {
        var crash = new FailQuestionInsert();
        if (kind == "memory")
        {
            var memory = new InMemoryChangeSetStore();
            return new Rig(memory, new InMemoryQuestionStore(memory), crash, new ServiceCollection().BuildServiceProvider());
        }
        var use = dbs.Fresh(Enum.Parse<Provider>(kind));
        var s = new ServiceCollection();
        s.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        s.AddLogging();
        s.AddDbContext<CleanDb>(o => { use(o); o.AddInterceptors(crash); });
        s.AddVetoable<CleanDb>();
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<CleanDb>().Database.EnsureCreated();
        return new Rig(sp.GetRequiredService<IChangeSetStore>(), sp.GetRequiredService<IQuestionStore>(), crash, sp);
    }

    private static readonly DateTimeOffset T = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private static async Task<ChangeSet> Change(IChangeSetStore store)
    {
        var cs = Coherent.Change(new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("x", "s", "{}"), Diff = Diff.Empty, Fingerprint = "", RequiredApprovals = 1, CreatedAtUtc = T, ExpiresAtUtc = T.AddDays(1),
        });
        await store.InsertAsync(cs, Coherent.Proposed(cs), [], default);
        return cs;
    }

    private static (Question Q, AuditDraft A) Ask(ChangeSet cs, string who, Guid? id = null)
    {
        var q = new Question { Id = id ?? Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = who, AskedAtUtc = T, StatusAtAsk = cs.Status, Text = "why 200?" };
        return (q, new AuditDraft(cs.Id, QuestionAudit.Asked, who, T, $"{{\"questionId\":\"{q.Id}\"}}"));
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task A_question_and_its_Asked_entry_are_one_write_and_the_same_id_is_the_same_turn(string kind)
    {
        var rig = Make(kind);
        await using var _ = rig.Life;
        var cs = await Change(rig.Changes);
        var (q, a) = Ask(cs, "nora");
        var (first, inserted) = await rig.Questions.AskAsync(q, a, default);
        Assert.True(inserted);
        Assert.Equal(1, first.Seq);
        var (again, twice) = await rig.Questions.AskAsync(q with { Text = "another text" }, a, default); // a double click
        Assert.False(twice);
        Assert.Equal(("why 200?", 1), (again.Text, again.Seq));
        var chain = await rig.Changes.GetAuditAsync(cs.Id, default);
        Assert.Equal(["Proposed", "Asked"], chain.Select(e => e.Event)); // one Asked entry, in the change's own chain
        Assert.True(AuditVerifier.Verify(cs, chain).Intact);
        Assert.True((await AuditVerifier.VerifyAllAsync(rig.Changes, default)).Intact); // the whole log too: Asked moves no version
        var stored = (await rig.Changes.GetAsync(cs.Id, default))!;
        Assert.Equal((cs.Version, cs.Status), (stored.Version, stored.Status)); // a question never changes the suggestion
        // The stream's version is still the change's own: an Asked entry moves none.
        Assert.Equal([1L, 1L], (await rig.Changes.GetAuditAfterAsync(0, 10, default)).Where(p => p.ChangeSetId == cs.Id).Select(p => p.Version));
    }

    private static AuditDraft Landed(ChangeSet cs, Question q) => new(cs.Id, QuestionAudit.Answered, q.AskedBy, T, $"{{\"questionId\":\"{q.Id}\"}}");

    [Theory, MemberData(nameof(Stores))]
    public async Task Seq_counts_per_change_answers_are_kept_once_and_counts_are_per_person(string kind)
    {
        var rig = Make(kind);
        await using var _ = rig.Life;
        var cs = await Change(rig.Changes);
        var other = await Change(rig.Changes);
        var q1 = (await rig.Questions.AskAsync(Ask(cs, "nora").Q, Ask(cs, "nora").A, default)).Question;
        var q2 = (await rig.Questions.AskAsync(Ask(cs, "marcus").Q, Ask(cs, "marcus").A, default)).Question;
        var q3 = (await rig.Questions.AskAsync(Ask(other, "nora").Q, Ask(other, "nora").A, default)).Question;
        Assert.Equal((1, 2, 1), (q1.Seq, q2.Seq, q3.Seq));
        var answered = q1 with
        {
            AnswerText = "Stock is 100.", Model = "m", Steps = [new QuestionStep("get", "Order", ["1048"], ["Id", "Paid"])],
            Reads = [new QuestionRead("Order", ["Id", "Paid"], ["1048"])], Facts = [new QuestionFact("get", "Order", "1048", "Paid", "100")],
        };
        Assert.True(await rig.Questions.AnswerAsync(answered, Landed(cs, q1), default));
        Assert.False(await rig.Questions.AnswerAsync(q1 with { AnswerError = "late" }, Landed(cs, q1), default)); // one answer only
        var chain = await rig.Changes.GetAuditAsync(cs.Id, default);
        Assert.Equal(["Proposed", "Asked", "Asked", "Answered"], chain.Select(e => e.Event)); // one Answered entry, with the answer
        Assert.True(AuditVerifier.Verify(cs, chain).Intact);
        var read = (await rig.Questions.GetAsync(q1.Id, default))!;
        Assert.Equal(("Stock is 100.", null, "1048", "100"), (read.AnswerText, read.AnswerError, read.Reads[0].Keys[0], read.Facts[0].Value));
        Assert.Equal(T, read.AskedAtUtc);
        Assert.Equal([q2.Id], (await rig.Questions.ListAsync(cs.Id, 1, 10, default)).Select(q => q.Id));
        var counts = await rig.Questions.CountsAsync([cs.Id, other.Id, Guid.NewGuid()], default);
        Assert.Equal((1, 1, 1), (counts[cs.Id]["nora"], counts[cs.Id]["marcus"], counts[other.Id]["nora"]));
        Assert.Equal(3, counts.Count);
    }

    /// <summary>Rehearsal 2: the model's own words are kept beside the scrubbed answer (for auditors), and a turn without them reads null.</summary>
    [Theory, MemberData(nameof(Stores))]
    public async Task The_models_own_words_are_kept_beside_the_answer(string kind)
    {
        var rig = Make(kind);
        await using var _ = rig.Life;
        var cs = await Change(rig.Changes);
        var q1 = (await rig.Questions.AskAsync(Ask(cs, "nora").Q, Ask(cs, "nora").A, default)).Question;
        var q2 = (await rig.Questions.AskAsync(Ask(cs, "marcus").Q, Ask(cs, "marcus").A, default)).Question;
        Assert.True(await rig.Questions.AnswerAsync(q1 with { AnswerText = "The trail lists Restock.", AnswerModelText = "The trail lists stock_add." }, Landed(cs, q1), default));
        Assert.True(await rig.Questions.AnswerAsync(q2 with { AnswerError = "The assistant could not answer." }, Landed(cs, q2), default));
        var read = (await rig.Questions.GetAsync(q1.Id, default))!;
        Assert.Equal(("The trail lists Restock.", "The trail lists stock_add."), (read.AnswerText, read.AnswerModelText));
        Assert.Null((await rig.Questions.ListAsync(cs.Id, 1, 10, default)).Single().AnswerModelText);
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task Asking_about_a_change_that_is_not_there_writes_nothing(string kind)
    {
        var rig = Make(kind);
        await using var _ = rig.Life;
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = Principal.Human("jordan"), Initiator = InitiatorKind.Human,
            Action = new ActionCall("x", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1, CreatedAtUtc = T, ExpiresAtUtc = T,
        };
        var (q, a) = Ask(cs, "nora");
        await Assert.ThrowsAsync<VetoableException>(() => rig.Questions.AskAsync(q, a, default));
        Assert.Null(await rig.Questions.GetAsync(q.Id, default));
        Assert.Empty(await rig.Changes.GetAuditAsync(cs.Id, default));
    }

    /// <summary>Test 5: a crash between the Asked entry and the question row leaves neither.</summary>
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_crash_between_the_question_and_its_entry_leaves_neither(Provider p)
    {
        var rig = Make(p.ToString());
        await using var _ = rig.Life;
        var cs = await Change(rig.Changes);
        var (q, a) = Ask(cs, "nora");
        rig.Crash.On = true;
        await Assert.ThrowsAnyAsync<Exception>(() => rig.Questions.AskAsync(q, a, default));
        rig.Crash.On = false;
        Assert.Null(await rig.Questions.GetAsync(q.Id, default));
        Assert.Equal(["Proposed"], (await rig.Changes.GetAuditAsync(cs.Id, default)).Select(e => e.Event));
    }

    /// <summary>A decision and questions at once: one chain, never forked (the row lock comes first, ADR 0023 notes).</summary>
    [Theory, MemberData(nameof(Stores))]
    public async Task Questions_and_a_decision_at_once_keep_one_intact_chain(string kind)
    {
        var rig = Make(kind);
        await using var _ = rig.Life;
        var cs = await Change(rig.Changes);
        var asks = Enumerable.Range(0, 6).Select(i => Task.Run(() => { var (q, a) = Ask(cs, $"p{i}"); return rig.Questions.AskAsync(q, a, default); })).ToList();
        var (rejected, rejection) = Coherent.Decided(cs, "priya", Decision.Reject, T, "no");
        var decided = Task.Run(() => rig.Changes.TryUpdateAsync(rejected, 1, rejection, [], default));
        try { await Task.WhenAll(asks); } catch (Exception) { } // a provider may refuse a writer under contention: never a fork
        Assert.True(await decided);
        var chain = await rig.Changes.GetAuditAsync(cs.Id, default);
        Assert.True(AuditVerifier.Verify((await rig.Changes.GetAsync(cs.Id, default))!, chain).Intact);
        Assert.Equal(chain.Count, chain.Select(e => e.PrevHash).Distinct().Count()); // no two entries after one
        var stored = await rig.Questions.ListAsync(cs.Id, 0, 10, default);
        Assert.Equal(Enumerable.Range(1, stored.Count), stored.Select(q => q.Seq));
        Assert.Equal(stored.Count, chain.Count(e => e.Event == QuestionAudit.Asked));
    }
}
