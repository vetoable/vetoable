namespace Vetoable;

/// <summary>Decisions of people on a ChangeSet: approve, reject, withdraw; and expiry.</summary>
public sealed partial class ChangeSetService
{
    /// <param name="expectedVersion">The version the approver saw (If-Match): another one is a VersionMismatchException.</param>
    public async Task<ChangeSet> ApproveAsync(Guid id, Principal approver, string? reason = null, CancellationToken ct = default, long? expectedVersion = null)
    {
        var cs = await Load(id, ct);
        EnsureVersion(cs, expectedVersion); // the write below is CAS on this version: nothing slips in between
        EnsureStatus(cs, ChangeSetStatus.Pending, "Approve");
        EnsureInstalled(cs);
        EnsureCanDecide(cs, approver); // rights first: nobody without them causes any write (N11)
        // The right, and every row (ADR 0006; the rule reading uses: rows the change creates count too).
        if (await CannotDecideAsync(approver, cs, "approve", "; the approval is not accepted.", ct) is { } refusal)
            throw new VetoableForbiddenException(refusal);
        await EnsureNotExpired(cs, ct, "Approve");
        // E11: an approval counts only from someone who may read every entity the change touches.
        var reads = ReadsFor(cs);
        foreach (var entity in cs.Diff.Changes.Select(c => c.Entity).Distinct())
            if (!await reads.CanReadAsync(approver, entity, ct))
                throw new VetoableForbiddenException($"{approver.Id} cannot see every change; the approval is not accepted.");
        if (cs.Approvals.Any(a => a.ApproverId == approver.Id))
            throw new VetoableException($"{approver.Id} has already decided on {cs.Id}.");

        // The approval says what it approves (ADR 0029 §6): the fingerprint as it is now, and whether the author decided on their own.
        var approval = Decided(cs, approver, Decision.Approve, reason);
        var next = cs with { Version = cs.Version + 1, Approvals = cs.Approvals.Append(approval).ToList() };
        var complete = Counted(next).Count >= cs.RequiredApprovals;
        var applyNow = complete && _options.AutoApplyOnFinalApproval && TrialRule.MayApply(cs);
        next = next with { Status = complete ? ChangeSetStatus.Approved : ChangeSetStatus.Pending, ApplyRequested = applyNow };
        // The approval that is applied at once takes the apply in its own write (ADR 0032): from the moment anyone can read
        // "Approved", this request is the one runner, and the background apply does not start a second one beside it.
        DateTimeOffset? held = applyNow && store is IApplyClaims ? clock.UtcNow + _options.EffectiveApplyLease : null;
        await Write(next, cs.Version, complete ? "Approved" : "ApprovalAdded", approver, AuditPayload.Decision(approval), ct, approval.AtUtc, held);

        if (applyNow) return await ApplyCoreAsync(id, approver, ct, held: held); // the last approver is the actor of the apply (B28)
        return next;
    }

    public async Task<ChangeSet> RejectAsync(Guid id, Principal approver, string reason, CancellationToken ct = default, long? expectedVersion = null)
    {
        var cs = await Load(id, ct);
        EnsureVersion(cs, expectedVersion);
        EnsureStatus(cs, ChangeSetStatus.Pending, "Reject");
        EnsureCanDecide(cs, approver);
        // The same rule as approving: a suggestion that changes a row outside the person's row scope is not theirs to reject (ADR 0006).
        // One whose action is no longer installed is rejected by the right alone (docs/extending.md): its rows are of entities the
        // model no longer has, and no row scope can be asked about those.
        var refusal = IsInstalled(cs) ? await CannotDecideAsync(approver, cs, "reject", "; the rejection is not accepted.", ct)
            : await MayApproveAsync(approver, cs, ct) ? null : $"{approver.Id} may not reject {cs.Id}.";
        if (refusal is not null) throw new VetoableForbiddenException(refusal);
        await EnsureNotExpired(cs, ct, "Reject"); // an expired change is Expired, not Rejected

        var rejection = Decided(cs, approver, Decision.Reject, reason);
        var next = cs with
        {
            Version = cs.Version + 1,
            Status = ChangeSetStatus.Rejected,
            Approvals = cs.Approvals.Append(rejection).ToList(),
            StatusReason = reason,
        };
        await Write(next, cs.Version, "Rejected", approver, AuditPayload.Decision(rejection), ct, rejection.AtUtc);
        return next;
    }

    /// <summary>A decision with its evidence: one time for it and its audit entry, the fingerprint decided on, the development mark.</summary>
    private Approval Decided(ChangeSet cs, Principal by, Decision decision, string? reason) => new(by.Id, decision, Now(), reason)
    {
        Fingerprint = cs.Fingerprint,
        SelfApprovalInDevelopment = ApprovalEvidence.IsAuthor(cs, by.Id), // reached only with the switch on, in Development (EnsureCanDecide)
    };

    public async Task<ChangeSet> WithdrawAsync(Guid id, Principal author, CancellationToken ct = default, long? expectedVersion = null)
    {
        var cs = await Load(id, ct);
        EnsureVersion(cs, expectedVersion);
        EnsureStatus(cs, ChangeSetStatus.Pending, "Withdraw");
        // The author is a subject of a kind: a customer or an agent that happens to have the person's id is not the author (finding 16).
        if (cs.Author.Subject.Id != author.Subject.Id || cs.Author.Subject.Kind != author.Subject.Kind) throw new VetoableForbiddenException("Only the author may withdraw.");
        var next = cs with { Version = cs.Version + 1, Status = ChangeSetStatus.Withdrawn };
        await Write(next, cs.Version, "Withdrawn", author, AuditPayload.Empty, ct);
        return next;
    }

    public async Task<ChangeSet> ExpireAsync(Guid id, CancellationToken ct = default)
    {
        var cs = await Load(id, ct);
        if (cs.Status is not (ChangeSetStatus.Pending or ChangeSetStatus.Approved)) throw new InvalidTransitionException(cs.Id, cs.Status, "Expire");
        if (!IsExpired(cs)) throw new VetoableException($"{cs.Id} has not expired yet.");
        return await MarkTerminal(cs, ChangeSetStatus.Expired, StatusReasons.Expired, ct);
    }
}
