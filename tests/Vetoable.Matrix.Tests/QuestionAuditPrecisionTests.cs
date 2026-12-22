using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>
/// The question endpoint stamps its audit entries with the clock's time. A Linux clock has 100 ns ticks and PostgreSQL keeps
/// microseconds, so an unrounded stamp was hashed in memory but read back cut, and the chain looked tampered with after every
/// question. macOS clocks have microseconds only, which hid it. The stamp here always has a sub-microsecond part.
/// </summary>
[Collection("db")]
public class QuestionAuditPrecisionTests(Databases dbs)
{
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_question_and_its_answer_stamped_with_a_fine_clock_leave_the_chain_intact(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var store = shop.Services.GetRequiredService<IQuestionStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), Principal.Human("jordan"), InitiatorKind.Human);
        var fine = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_567); // ends in 7 ticks: not whole microseconds
        var q = new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = "marcus", AskedAtUtc = fine, StatusAtAsk = cs.Status, Text = "why?" };
        var (asked, _) = await store.AskAsync(q, new AuditDraft(cs.Id, QuestionAudit.Asked, "marcus", fine, "{}"), default);
        Assert.True(await store.AnswerAsync(asked with { AnswerText = "Because." }, new AuditDraft(cs.Id, QuestionAudit.Answered, "marcus", fine.AddTicks(3), "{}"), default));
        var changes = shop.Services.GetRequiredService<IChangeSetStore>();
        var now = (await changes.GetAsync(cs.Id, default))!;
        var chain = await changes.GetAuditAsync(cs.Id, default);
        Assert.Equal(["Proposed", "Asked", "Answered"], chain.Select(e => e.Event));
        Assert.All(chain, e => Assert.Equal(0, e.AtUtc.Ticks % TimeSpan.TicksPerMicrosecond));
        Assert.True(AuditVerifier.Verify(now, chain).Intact);
    }
}
