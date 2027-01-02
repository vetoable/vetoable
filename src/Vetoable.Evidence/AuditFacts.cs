namespace Vetoable;

/// <summary>
/// What a chain says about its suggestion, kept as the entries pass (ADR 0029 §9): the Proposed entry, the decisions in order, the
/// Applied entry and the status the events lead to. <see cref="Compare"/> then names every element of the stored suggestion
/// that is not what the chain says. A few short strings per chain: the whole-log verify keeps one of these for every suggestion.
/// </summary>
internal sealed class AuditFacts
{
    private AuditEntry? _proposed, _applied;
    private readonly List<(AuditEntry Entry, Decision Decision)> _decisions = [];
    private ChangeSetStatus? _status;
    private (long Seq, string Event)? _unknown;

    /// <summary>The status each transition leads to; null leaves it as it was (a mark on the original of a take-back).</summary>
    private static readonly Dictionary<string, ChangeSetStatus?> Leads = new(StringComparer.Ordinal)
    {
        ["Proposed"] = ChangeSetStatus.Pending, ["ApprovalAdded"] = ChangeSetStatus.Pending,
        ["Approved"] = ChangeSetStatus.Approved, ["ApplyRetryScheduled"] = ChangeSetStatus.Approved,
        ["Applied"] = ChangeSetStatus.Applied, ["Reinstated"] = ChangeSetStatus.Applied,
        ["Rejected"] = ChangeSetStatus.Rejected, ["Withdrawn"] = ChangeSetStatus.Withdrawn, ["Expired"] = ChangeSetStatus.Expired,
        ["Stale"] = ChangeSetStatus.Stale, ["Failed"] = ChangeSetStatus.Failed, ["Reverted"] = ChangeSetStatus.Reverted,
        ["RevertProposed"] = null,
    };

    public void Add(AuditEntry e)
    {
        if (AuditEvents.MovesNoVersion(e.Event)) return; // a question, a package's entry: not about the suggestion's state
        if (!Leads.TryGetValue(e.Event, out var status)) { _unknown ??= (e.Seq, e.Event); return; }
        if (status is { } s) _status = s;
        switch (e.Event)
        {
            case "Proposed": _proposed ??= e; break;
            case "ApprovalAdded" or "Approved": _decisions.Add((e, Decision.Approve)); break;
            case "Rejected": _decisions.Add((e, Decision.Reject)); break;
            case "Applied": _applied = e; break;
        }
    }

    public IReadOnlyList<AuditProblem> Compare(ChangeSet cs)
    {
        var problems = new List<AuditProblem>();
        void Say(string element, long? seq, string text) => problems.Add(new(AuditProblem.SuggestionChanged, cs.Id, seq, text) { Element = element });

        if (_unknown is { } unknown) // a later version wrote it: nothing after it can be judged by this one, so nothing else is said
            return [new(AuditProblem.UnknownEvent, cs.Id, unknown.Seq, $"Audit entry {unknown.Seq} of {cs.Id} has the event '{unknown.Event}', which this version does not know: a newer version of Vetoable wrote it, and this one cannot check the suggestion against its log.")];
        if (_proposed is not { } p)
        {
            Say(AuditElement.Status, null, $"The log of {cs.Id} does not begin with a Proposed entry.");
            return problems;
        }
        var v2 = p.HashVersion >= 2;
        var said = p.PayloadJson;
        var recorded = AuditPayload.Text(said, "fingerprint");

        if (recorded != cs.Fingerprint)
            Say(AuditElement.Fingerprint, p.Seq, $"The stored fingerprint of {cs.Id} is not the one its Proposed entry recorded.");
        if (!DiffFingerprint.Matches(cs.Diff, recorded))
            Say(AuditElement.Diff, p.Seq, $"The stored diff of {cs.Id} is not the one that was proposed: its fingerprint is not the one the Proposed entry recorded.");
        else if (v2 && AuditPayload.Text(said, "record") != DiffFingerprint.RecordOf(cs.Diff))
            Say(AuditElement.Diff, p.Seq, $"The stored diff of {cs.Id} is not the one that was proposed: a name shown to people, or a replayed value, was changed.");

        if (_status is { } status && status != cs.Status)
            Say(AuditElement.Status, null, $"{cs.Id} is stored as {cs.Status}, but its log leads to {status}.");

        Decisions(cs, recorded, Say);

        if (_applied is null != cs.AppliedDiff is null)
            Say(AuditElement.AppliedDiff, _applied?.Seq, _applied is null
                ? $"{cs.Id} has a stored applied diff, but its log has no Applied entry."
                : $"The log of {cs.Id} says it was applied, but no applied diff is stored.");
        if (_applied is { } applied)
        {
            if (AuditPayload.Text(applied.PayloadJson, "fingerprint") != recorded)
                Say(AuditElement.Fingerprint, applied.Seq, $"The Applied entry of {cs.Id} names another fingerprint than its Proposed entry.");
            if (applied.HashVersion >= 2 && cs.AppliedDiff is { } stored && AuditPayload.Text(applied.PayloadJson, "appliedRecord") != DiffFingerprint.RecordOf(stored))
                Say(AuditElement.AppliedDiff, applied.Seq, $"The stored applied diff of {cs.Id} is not the one its Applied entry recorded.");
        }

        if (AuditPayload.OriginOf(said) is not { } origin || !ChangeSetOrigin.Same(origin, cs.Origin))
            Say(AuditElement.Origin, p.Seq, $"The stored origin of {cs.Id} (its trial mark, its instructions, its run) is not the one its Proposed entry recorded.");
        if (AuditPayload.Whole(said, "requiredApprovals") != cs.RequiredApprovals)
            Say(AuditElement.RequiredApprovals, p.Seq, $"{cs.Id} is stored as needing {cs.RequiredApprovals} approvals, but its Proposed entry says {AuditPayload.Whole(said, "requiredApprovals")?.ToString() ?? "nothing"}.");
        if (AuditPayload.Text(said, "actionName") != cs.Action.ActionName
            || v2 && (AuditPayload.Text(said, "signatureHash") != cs.Action.SignatureHash || AuditPayload.Text(said, "argumentsHash") != AuditPayload.ArgumentsHash(cs.Action.ArgumentsJson)))
            Say(AuditElement.Action, p.Seq, $"The stored action of {cs.Id} (its name, its code version or its arguments) is not the one its Proposed entry recorded.");
        if (p.ActorId != cs.Author.AuditId)
            Say(AuditElement.Author, p.Seq, $"The stored author of {cs.Id} is not the one who proposed it.");
        if (AuditPayload.Text(said, "modelHash") != cs.ModelHash)
            Say(AuditElement.ModelHash, p.Seq, $"The stored model hash of {cs.Id} is not the one its Proposed entry recorded.");
        if (!v2) return problems;

        if (AuditPayload.Text(said, "expiresAtUtc") != CanonicalText.Time(cs.ExpiresAtUtc))
            Say(AuditElement.Expiry, p.Seq, $"The stored expiry of {cs.Id} is not the one its Proposed entry recorded.");
        if (AuditPayload.Text(said, "revertOf") != cs.RevertOf?.ToString("D"))
            Say(AuditElement.RevertOf, p.Seq, $"What {cs.Id} takes back is not what its Proposed entry recorded.");
        if (AuditPayload.Text(said, "initiator") != cs.Initiator.ToString())
            Say(AuditElement.Initiator, p.Seq, $"What started {cs.Id} (a person, an agent, an event) is not what its Proposed entry recorded.");
        if (p.AtUtc.UtcTicks != cs.CreatedAtUtc.UtcTicks)
            Say(AuditElement.CreatedAt, p.Seq, $"The stored creation time of {cs.Id} is not the time of its Proposed entry.");
        return problems;
    }

    private void Decisions(ChangeSet cs, string? recorded, Action<string, long?, string> say)
    {
        if (_decisions.Count != cs.Approvals.Count)
        {
            say(AuditElement.Approvals, null, $"{cs.Id} has {cs.Approvals.Count} stored decisions, but its log has {_decisions.Count}.");
            return;
        }
        for (var i = 0; i < _decisions.Count; i++)
        {
            var (e, decision) = _decisions[i];
            var stored = cs.Approvals[i];
            var same = stored.ApproverId == e.ActorId && stored.Decision == decision && stored.Reason == AuditPayload.Text(e.PayloadJson, "reason");
            if (e.HashVersion >= 2)
            {
                var approved = AuditPayload.Text(e.PayloadJson, "fingerprint");
                same = same && stored.Fingerprint == approved && stored.SelfApprovalInDevelopment == (AuditPayload.Flag(e.PayloadJson, "selfApprovalInDevelopment") ?? false)
                       && stored.AtUtc.UtcTicks == e.AtUtc.UtcTicks;
                if (approved != recorded)
                    say(AuditElement.Fingerprint, e.Seq, $"The decision in audit entry {e.Seq} of {cs.Id} was made on another fingerprint than its Proposed entry recorded.");
            }
            if (!same)
                say(AuditElement.Approvals, e.Seq, $"The stored decision of {stored.ApproverId} on {cs.Id} is not the one audit entry {e.Seq} recorded (who, what, why, on which diff, or when).");
        }
    }
}

/// <summary>The parts of a stored suggestion that a verify compares with its chain: <see cref="AuditProblem.Element"/>.</summary>
public static class AuditElement
{
    public const string Diff = "diff", Fingerprint = "fingerprint", Status = "status", Approvals = "approvals", AppliedDiff = "appliedDiff",
        Origin = "origin", RequiredApprovals = "requiredApprovals", Action = "action", Author = "author", Expiry = "expiry",
        RevertOf = "revertOf", CreatedAt = "createdAt", ModelHash = "modelHash", Initiator = "initiator", StoredCopy = "storedCopy";
}
