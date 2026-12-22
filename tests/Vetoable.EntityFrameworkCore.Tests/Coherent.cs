namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// For store contract tests that write suggestions by hand, without the service: a suggestion and audit entries that say the
/// same thing, as the service would write them. A verify now compares the two (ADR 0029 §9), so a made-up "{}" entry no longer passes.
/// </summary>
public static class Coherent
{
    /// <summary>The suggestion with the fingerprint of its own diff.</summary>
    public static ChangeSet Change(ChangeSet cs) => cs with { Fingerprint = DiffFingerprint.Compute(cs.Diff) };

    /// <summary>Its Proposed entry: by its author, at its creation, with the payload the service writes.</summary>
    public static AuditDraft Proposed(ChangeSet cs) => new(cs.Id, "Proposed", cs.Author.AuditId, cs.CreatedAtUtc, AuditPayload.Proposed(cs));

    /// <summary>A decision as the service records it: the next version with the approval in it, and the entry that says the same.</summary>
    public static (ChangeSet Next, AuditDraft Audit) Decided(ChangeSet cs, string who, Decision decision, DateTimeOffset at, string? reason = null)
    {
        var approval = new Approval(who, decision, at, reason) { Fingerprint = cs.Fingerprint };
        var approvals = cs.Approvals.Append(approval).ToList();
        var status = decision == Decision.Reject ? ChangeSetStatus.Rejected
            : approvals.Count(a => a.Decision == Decision.Approve) >= cs.RequiredApprovals ? ChangeSetStatus.Approved : ChangeSetStatus.Pending;
        var name = status switch { ChangeSetStatus.Rejected => "Rejected", ChangeSetStatus.Approved => "Approved", _ => "ApprovalAdded" };
        return (cs with { Version = cs.Version + 1, Status = status, Approvals = approvals }, new AuditDraft(cs.Id, name, who, at, AuditPayload.Decision(approval)));
    }
}
