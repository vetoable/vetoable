namespace Vetoable.Core.Tests;

/// <summary>One table of the glossary's status words (docs/glossary.md), for the chat's notice and the explain context.</summary>
public class ChangeSetStatusWordsTests
{
    [Fact]
    public void Every_status_has_words_and_none_is_the_api_name()
    {
        foreach (var status in Enum.GetValues<ChangeSetStatus>())
        {
            var said = ChangeSetStatusWords.Of(status);
            var happened = ChangeSetStatusWords.Happened(status);
            Assert.False(string.IsNullOrWhiteSpace(said), status.ToString());
            Assert.NotEqual("changed", happened);
            if (status is ChangeSetStatus.Pending or ChangeSetStatus.Stale or ChangeSetStatus.Reverted)
                Assert.NotEqual(status.ToString(), said); // "Waiting for others", "Out of date", "Taken back"
        }
        Assert.Equal(("Waiting for you", "Taken back", "was taken back"),
            (ChangeSetStatusWords.Of(ChangeSetStatus.Pending, mayApprove: true), ChangeSetStatusWords.Of(ChangeSetStatus.Reverted), ChangeSetStatusWords.Happened(ChangeSetStatus.Reverted)));
    }
}
