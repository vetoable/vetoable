namespace Vetoable;

/// <summary>
/// The statuses in people's words (docs/glossary.md, "The seven statuses"), for text the model writes to people and the
/// lines the server writes for them: "Waiting for others", "Applied", "Taken back" - never "Pending" or "Reverted".
/// </summary>
internal static class ChangeSetStatusWords
{
    /// <summary>The status as a card says it; a waiting one is "Waiting for you" when this person may approve it.</summary>
    public static string Of(ChangeSetStatus status, bool mayApprove = false, bool outOfDate = false) => status switch
    {
        ChangeSetStatus.Pending when outOfDate => "Out of date",
        ChangeSetStatus.Pending => mayApprove ? "Waiting for you" : "Waiting for others",
        ChangeSetStatus.Approved => "Approved",
        ChangeSetStatus.Applied => "Applied",
        ChangeSetStatus.Rejected => "Rejected",
        ChangeSetStatus.Withdrawn => "Withdrawn",
        ChangeSetStatus.Expired => "Expired",
        ChangeSetStatus.Stale => "Out of date",
        ChangeSetStatus.Failed => "Failed",
        ChangeSetStatus.Reverted => "Taken back",
        _ => status.ToString(),
    };

    /// <summary>What happened to a suggestion, as the end of a sentence: "was applied", "is out of date", "was taken back".</summary>
    public static string Happened(ChangeSetStatus status) => status switch
    {
        ChangeSetStatus.Pending => "is waiting for approval",
        ChangeSetStatus.Approved => "was approved",
        ChangeSetStatus.Applied => "was applied",
        ChangeSetStatus.Rejected => "was rejected",
        ChangeSetStatus.Withdrawn => "was withdrawn",
        ChangeSetStatus.Expired => "expired",
        ChangeSetStatus.Stale => "is out of date",
        ChangeSetStatus.Failed => "could not be applied",
        ChangeSetStatus.Reverted => "was taken back",
        _ => "changed",
    };
}
