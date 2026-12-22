using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0023: a question is at most QuestionRow.MaxText characters; longer is refused before anything is written.</summary>
public class QuestionLengthTests
{
    [Fact]
    public async Task A_question_up_to_the_limit_is_kept_and_a_longer_one_writes_nothing()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Principal.Human("jordan"), InitiatorKind.Human);
        var questions = shop.Services.GetRequiredService<IQuestionStore>();
        (Question, AuditDraft) Ask(int length) => (
            new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = "priya", AskedAtUtc = DateTimeOffset.UtcNow, StatusAtAsk = cs.Status, Text = new string('q', length) },
            new AuditDraft(cs.Id, QuestionAudit.Asked, "priya", DateTimeOffset.UtcNow, "{}"));

        var (atLimit, a1) = Ask(QuestionRow.MaxText);
        Assert.True((await questions.AskAsync(atLimit, a1, default)).Inserted);
        var (tooLong, a2) = Ask(QuestionRow.MaxText + 1);
        Assert.Equal($"A question is at most {QuestionRow.MaxText} characters.",
            (await Assert.ThrowsAsync<VetoableException>(() => questions.AskAsync(tooLong, a2, default))).Message);
        Assert.Null(await questions.GetAsync(tooLong.Id, default));
        Assert.Equal([atLimit.Id], (await questions.ListAsync(cs.Id, 0, 10, default)).Select(q => q.Id));
    }
}
