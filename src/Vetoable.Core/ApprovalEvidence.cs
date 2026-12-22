namespace Vetoable;

/// <summary>Which approvals count toward a suggestion's requirement (ADR 0029 §6): the one rule approve, apply and the card share.</summary>
internal static class ApprovalEvidence
{
    /// <summary>
    /// Whether the approval was given for this fingerprint. One with no fingerprint was written before fingerprints had versions,
    /// and stands only for a version 1 fingerprint: removing the fingerprint from an approval never makes it fit a newer suggestion.
    /// </summary>
    public static bool Covers(Approval a, string fingerprint) =>
        a.Fingerprint is null ? DiffFingerprint.VersionOf(fingerprint) == 1 : a.Fingerprint == fingerprint;

    /// <summary>
    /// The approvals that count: an Approve, once per person, given for the suggestion's own fingerprint, and not the author's own
    /// unless it carries the development mark and the switch is still on.
    /// </summary>
    public static IReadOnlyList<Approval> Counted(ChangeSet cs, bool selfApprovalAllowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return cs.Approvals.Where(a => a.Decision == Decision.Approve && Covers(a, cs.Fingerprint)
            && (!IsAuthor(cs, a.ApproverId) || a.SelfApprovalInDevelopment && selfApprovalAllowed)
            && seen.Add(a.ApproverId)).ToList();
    }

    /// <summary>An Approve that was given for another diff than the one being applied: it must stop the apply, whatever the status says.</summary>
    public static Approval? ForAnotherDiff(ChangeSet cs) =>
        cs.Approvals.FirstOrDefault(a => a.Decision == Decision.Approve && !Covers(a, cs.Fingerprint));

    /// <summary>The one deciding has the id of the one who asked (directly or through an agent). Ids are compared as the host gives them, byte for byte.</summary>
    public static bool IsAuthor(ChangeSet cs, string personId) => cs.Author.Subject.Id == personId;
}
