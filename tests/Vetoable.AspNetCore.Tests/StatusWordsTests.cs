using static Vetoable.AspNetCore.Tests.QuestionKit;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Rehearsal 4: an answer said "currently Pending". The explain context gives the status in the glossary's words.</summary>
public class StatusWordsTests
{
    [Fact]
    public async Task The_explain_context_says_the_status_as_people_read_it()
    {
        var model = new ExplainModel();
        await using var shop = Shop(model);
        var cs = await Propose(shop);
        await Ask(shop, "priya", cs.Id, "where does it stand?");
        var context = model.Calls[0].Messages[1].Text;
        Assert.DoesNotContain("\"status\":\"Pending\"", context);
        Assert.Contains("\"status\":\"Waiting for you\"", context); // Priya may approve it
        await Ask(shop, "jordan", cs.Id, "and for me?");
        Assert.Contains("\"status\":\"Waiting for others\"", model.Calls[^1].Messages[1].Text); // Jordan asked for it
    }

    [Theory]
    [InlineData(ChangeSetStatus.Pending, false, "Waiting for others")]
    [InlineData(ChangeSetStatus.Pending, true, "Waiting for you")]
    [InlineData(ChangeSetStatus.Applied, false, "Applied")]
    [InlineData(ChangeSetStatus.Reverted, false, "Taken back")]
    [InlineData(ChangeSetStatus.Stale, false, "Out of date")]
    public void Statuses_read_in_the_glossarys_words(ChangeSetStatus status, bool mayApprove, string words) =>
        Assert.Equal(words, ChangeSetStatusWords.Of(status, mayApprove));
}
