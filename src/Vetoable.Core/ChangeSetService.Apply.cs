namespace Vetoable;

/// <summary>The apply path (R3, R4, R8, B27-B30, ADR 0005 §3-§4): one transaction, retried attempts, a terminal state with a reason.</summary>
public sealed partial class ChangeSetService
{

    /// <summary>Applies as Vetoable itself. People use <see cref="ApplyAsync(Guid, Principal, CancellationToken, long?)"/>.</summary>
    /// <remarks>
    /// One runner applies a suggestion at a time (ADR 0032). When another one is applying it, this call does not run the action:
    /// it waits for that runner, up to 10 seconds, and returns what it left. After 10 seconds it returns the suggestion as it
    /// is, still Approved, with a <see cref="ChangeSet.StatusReason"/> that says it is being applied and when to try again.
    /// </remarks>
    public Task<ChangeSet> ApplyAsync(Guid id, CancellationToken ct = default) => ApplyCoreAsync(id, SystemPrincipal, ct);

    /// <summary>
    /// The sweeper's apply (ADR 0032): when another runner is applying the suggestion it does not wait for that runner, it
    /// returns the suggestion as it is and looks again on its next round.
    /// </summary>
    internal Task<ChangeSet> ApplyUnlessHeldAsync(Guid id, CancellationToken ct = default) => ApplyCoreAsync(id, SystemPrincipal, ct, wait: false);

    /// <summary>A person applies what is fully approved (B28, ADR 0029 §8); the audit names them.</summary>
    /// <remarks>As <see cref="ApplyAsync(Guid, CancellationToken)"/>: while another runner is applying it, this waits up to 10 seconds for that runner's result.</remarks>
    public async Task<ChangeSet> ApplyAsync(Guid id, Principal by, CancellationToken ct = default, long? expectedVersion = null)
    {
        var cs = await Load(id, ct); // for the rights; the version is checked on the copy the apply writes on (ApplyOnceAsync)
        if (await CannotApplyAsync(by, cs, ct) is { } refusal) throw new VetoableForbiddenException(refusal);
        return await ApplyCoreAsync(id, by, ct, expectedVersion);
    }

    /// <summary>
    /// Why this person may not press Apply, or null (ADR 0029 §8): a person acting directly, with the right to approve it, who may
    /// read every entity it changes and sees every row - the same as for approving. The author may apply only what others fully
    /// approved: their own approval never counts (outside the development switch), so the approvals must be complete without it.
    /// </summary>
    public async Task<string?> CannotApplyAsync(Principal by, ChangeSet cs, CancellationToken ct = default)
    {
        if (by.Kind != PrincipalKind.Human || by.Actor is not null) return "Only people may apply.";
        if (await CannotDecideAsync(by, cs, "apply", ", so may not apply it.", ct) is { } refusal) return refusal;
        foreach (var entity in cs.Diff.Changes.Select(c => c.Entity).Distinct())
            if (!await ReadsFor(cs).CanReadAsync(by, entity, ct)) return $"{by.Id} cannot see every change, so may not apply it.";
        // Asked of a suggestion that says it is approved: one that still waits is refused by its status, as for anyone.
        if (cs.Status == ChangeSetStatus.Approved && ApprovalEvidence.IsAuthor(cs, by.Id) && Counted(cs).Count < cs.RequiredApprovals)
            return "The author may apply only what others have fully approved.";
        return null;
    }

    /// <summary>
    /// Applies an Approved ChangeSet. Safe to retry after a crash: the store still says Approved until the commit. The loser of
    /// a race gets the result, not an error (B30).
    /// </summary>
    /// <param name="held">The claim the caller already took for this apply (the approval that made it Approved wrote it, ADR 0032).</param>
    /// <param name="wait">Whether to wait for another runner that is applying it and answer with what that one left (B30).</param>
    private async Task<ChangeSet> ApplyCoreAsync(Guid id, Principal by, CancellationToken ct, long? expectedVersion = null, DateTimeOffset? held = null, bool wait = true)
    {
        var waiting = System.Diagnostics.Stopwatch.StartNew();
        var lastTry = false;
        try
        {
            if (await store.GetAsync(id, ct) is { } trial && !TrialRule.MayApply(trial)) throw new VetoableException(TrialRule.NoApplyText); // ADR 0026 §5.5
            while (true)
            {
                try
                {
                    // A race lost on Vetoable's own rows (a question took the change's row) is not a failed attempt: tried again at once
                    // (ADR 0023). A race lost on the app's data is not retried here: it stays an attempt, as before (A22).
                    var attempt = 0; // the last attempt does not throw RaceLost: its lost race is an attempt like any other
                    return await RaceRetry.RunAsync(() =>
                    {
                        // The claim that comes with this try (the approval's, or the one the try before it kept) - unless its
                        // time has run out meanwhile: another runner may have it by now, so this try takes a fresh claim or is
                        // told that someone has it. Never the method beside another runner under a claim that no longer holds.
                        var mine = held is { } carried && IApplyClaims.Holds(carried, clock.UtcNow) ? held : null;
                        held = null;
                        return ApplyOnceAsync(id, by, ct, expectedVersion, retryNow: ++attempt < RaceRetry.Attempts, mine);
                    }, ex =>
                    {
                        if (ex is not RaceLostException lost) return false;
                        held = lost.Held; // the same runner, the same claim: nobody gets in between its tries
                        lost.Held = null;
                        return true;
                    }, ct);
                }
                catch (AnotherRunnerHasItException)
                {
                    // ADR 0032: another runner is applying it, so the method is not run here. What that runner left is the answer
                    // (B30). A caller waits for it for a while; the sweeper does not, it comes back on its next round. While it
                    // waits it only reads the claim: the checks of an apply (the audit log, the host's authorizer) are made
                    // again when the claim is free, not on every look.
                    for (var pause = ApplyPoll; ; pause = pause + pause < ApplyPollMax ? pause + pause : ApplyPollMax)
                    {
                        var now = await Load(id, ct);
                        if (now.Status != ChangeSetStatus.Approved || !wait) return now;
                        var heldUntil = store is IApplyClaims claims ? await HeldUntilAsync(claims, id, ct) : null;
                        if (heldUntil is null)
                        {
                            if (lastTry) return now; // it keeps slipping away: said as it is
                            lastTry = waiting.Elapsed >= ApplyWait;
                            await Task.Delay(pause, ct); // reads free, yet the claim was not to be had (a busy store): not in a tight loop
                            break; // free now: this caller takes it
                        }
                        // Still held after the wait: the runner is slow, or it died and its claim has not run out yet. Said in words,
                        // on the answer only - nothing is stored - so the card does not look like a press that did nothing.
                        if (waiting.Elapsed >= ApplyWait) return now with { StatusReason = StatusReasons.BeingApplied(heldUntil.Value - clock.UtcNow) };
                        await Task.Delay(pause, ct);
                    }
                }
            }
        }
        catch (ConcurrencyConflictException)
        {
            await GiveBackAsync(id, new ApplyClaim { Until = held });
            var now = await Load(id, ct);
            if (now.Status is ChangeSetStatus.Approved or ChangeSetStatus.Pending) throw;
            return now; // someone else finished it
        }
        catch (Exception ex)
        {
            // A claim not handed to an attempt - the one the approval wrote (the first read failed, the caller cancelled), or the
            // one a try that lost its race was to pass on: given back.
            await GiveBackAsync(id, new ApplyClaim { Until = held ?? (ex as RaceLostException)?.Held });
            throw;
        }
    }

    private sealed class RaceLostException : Exception
    {
        /// <summary>The claim of the attempt that lost: the next try of the same runner goes on under it (ADR 0032).</summary>
        public DateTimeOffset? Held;
    }

    /// <summary>Another runner holds the apply of this suggestion (ADR 0032): nothing was run and nothing was written here.</summary>
    private sealed class AnotherRunnerHasItException : Exception;

    /// <summary>How long a caller waits for the runner that is applying the suggestion before it answers "still approved".</summary>
    internal TimeSpan ApplyWait { get; set; } = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ApplyPoll = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ApplyPollMax = TimeSpan.FromMilliseconds(400);

    /// <summary>The claim of one attempt: until when it holds, and the suggestion as the attempt read it.</summary>
    private sealed class ApplyClaim
    {
        public DateTimeOffset? Until;
        public ChangeSet? Read;
    }

    /// <summary>
    /// One attempt under one claim (ADR 0032). The attempt's own write ends the claim (applied, a terminal state, a scheduled
    /// retry); an attempt that ends in any other way gives it back, so the suggestion does not wait out the claim's time.
    /// </summary>
    private async Task<ChangeSet> ApplyOnceAsync(Guid id, Principal by, CancellationToken ct, long? expectedVersion, bool retryNow = false, DateTimeOffset? held = null)
    {
        var claim = new ApplyClaim { Until = held };
        try
        {
            var result = await ApplyOnceAsync(id, by, ct, expectedVersion, retryNow, claim);
            if (claim.Read is { } read && result.Version == read.Version) await GiveBackAsync(id, claim); // it wrote nothing
            return result;
        }
        catch (RaceLostException lost)
        {
            // Lost its own last write to a question (ADR 0023) and is tried again at once: the claim goes with the runner to its
            // next try. Given back here, the sweeper could take it in between and the request would wait for its own apply.
            (lost.Held, claim.Until) = (claim.Until, null);
            throw;
        }
        catch (Exception)
        {
            await GiveBackAsync(id, claim);
            throw;
        }
    }

    /// <summary>
    /// The claim on this suggestion until the returned time, or null: another runner has it, or the store could not say now
    /// (SQLite's one writer is busy with the runner that has it; a deadlock) - which is the same answer for a runner that
    /// must not start beside another one.
    /// </summary>
    private async Task<DateTimeOffset?> TryClaimAsync(IApplyClaims claims, ChangeSet cs, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var until = now + _options.EffectiveApplyLease;
        try { return await claims.TryClaimApplyAsync(cs.Id, cs.Version, now, until, ct) ? until : null; }
        catch (Exception ex) when (TransientFailures.IsTransient(ex) && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Until when the apply is held; a store that cannot say now is read as "held" (for the lease from now), like a claim it cannot answer.</summary>
    private async Task<DateTimeOffset?> HeldUntilAsync(IApplyClaims claims, Guid id, CancellationToken ct)
    {
        try { return await claims.GetApplyHeldUntilAsync(id, clock.UtcNow, ct); }
        catch (Exception ex) when (TransientFailures.IsTransient(ex) && !ct.IsCancellationRequested) { return clock.UtcNow + _options.EffectiveApplyLease; }
    }

    /// <summary>Best effort, and never the caller's cancellation: a claim that cannot be given back runs out on its own.</summary>
    private async Task GiveBackAsync(Guid id, ApplyClaim claim)
    {
        if (claim.Until is not { } until || store is not IApplyClaims claims) return;
        claim.Until = null;
        try
        {
            if ((claim.Read ?? await store.GetAsync(id, CancellationToken.None)) is { } cs) await claims.ReleaseApplyAsync(cs, until, CancellationToken.None);
        }
        catch (Exception) { /* the store is away: the claim ends at its time */ }
    }

    private async Task<ChangeSet> ApplyOnceAsync(Guid id, Principal by, CancellationToken ct, long? expectedVersion, bool retryNow, ApplyClaim claim)
    {
        var cs = await Load(id, ct);
        claim.Read = cs;
        EnsureVersion(cs, expectedVersion);
        if (cs.Status == ChangeSetStatus.Applied) return cs; // a second click, or a race loser that came late: the result (B30)
        EnsureStatus(cs, ChangeSetStatus.Approved, "Apply");
        EnsureInstalled(cs);
        if (IsExpired(cs)) return await MarkTerminal(cs, ChangeSetStatus.Expired, StatusReasons.TooOld, ct);
        // The stored suggestion must be the one its audit entries describe (ADR 0029 §9): checked before anything runs, and again
        // inside the transaction. An edited row is refused here, not applied and found by a verify afterwards.
        if (await NotTheLogsAsync(cs, ct) is { } edited)
            return await MarkTerminal(cs, ChangeSetStatus.Failed, edited.Reason, ct, edited.PayloadJson);
        // An approval given for another diff stops the apply for good, whatever let the status through (ADR 0029 §6).
        if (ApprovalEvidence.ForAnotherDiff(cs) is { } other)
            return await MarkTerminal(cs, ChangeSetStatus.Failed, StatusReasons.ApprovedAnotherChange(other.ApproverId), ct);
        if (Counted(cs).Count < cs.RequiredApprovals) // R1, defensive: only approvals that count (once per person, never the author's own)
            throw new VetoableException($"{cs.Id} lacks approvals.");

        // R9: the action's code must be the one that was approved.
        if (catalog.CurrentSignatureHash(cs.Action.ActionName) != cs.Action.SignatureHash)
            return await MarkTerminal(cs, ChangeSetStatus.Stale, StatusReasons.CodeChanged, ct);

        // R8: permissions are re-checked at apply time - here for a fast refusal, and again inside the transaction (ADR 0029 §8).
        if (await RightLostAsync(cs, ct) is { } lost) return await MarkTerminal(cs, ChangeSetStatus.Failed, lost, ct);

        // ADR 0033: read-only for assistants is asked again, by what is declared now. The declaration is the running app's (its
        // classes and vetoable.json), so it cannot move during this attempt, and the apply writes exactly the entities of the approved
        // diff (R3): asked once, before the action's method runs.
        if (await ReadOnlyRefusalAsync(cs.Author, cs.Initiator, cs.Diff, ct) is { } readOnly)
            return await MarkTerminal(cs with { ReasonForPeopleOnly = readOnly.ForPeopleOnly }, ChangeSetStatus.Failed, StatusReasons.ReadOnlyNow(readOnly.Reason), ct);

        // ADR 0032: one runner. The claim is written, and visible to every instance, before the action's method runs; a runner
        // that does not get it runs nothing - it never counts on losing the last write. The approval that made the suggestion
        // Approved may have written the claim already (held).
        if (claim.Until is null && store is IApplyClaims claims)
        {
            if (await TryClaimAsync(claims, cs, ct) is not { } until) throw new AnotherRunnerHasItException();
            claim.Until = until;
        }

        var applied = cs with { Version = cs.Version + 1, Status = ChangeSetStatus.Applied };
        ApplyOutcome outcome;
        Diff? moved = null;
        var writingOwnRows = false; // the action ran and its writes went through: what is left is the change's own row and audit
        try
        {
            outcome = await applier.ApplyAsync(
                cs.Id, cs.Approvals.Where(a => a.Decision == Decision.Approve).Select(a => a.ApproverId).ToList(), // the approvals counted: what an action may read (ADR 0026 point 20)
                cs.Action, cs.Author, cs.Fingerprint, cs.Diff.Replay,
                cs.Approvals.Where(a => a.Decision == Decision.Approve).Select(a => Principal.Human(a.ApproverId))
                    .Concat(by.Kind == PrincipalKind.Human ? [by.Subject] : []).DistinctBy(p => p.Id).ToList(), // the one who applies is a person of the change (ADR 0028)
                async (actual, token) =>
                {
                    // The action has run and nothing is written yet: the rights once more, inside the transaction (ADR 0029 §8).
                    // A right lost since the first check rolls everything back.
                    // The row as this transaction reads it must still be what its log describes; then the rights once more.
                    if (await NotTheLogsAsync(await store.GetAsync(cs.Id, token) ?? cs, token) is { } editedNow) throw new RefusedInsideException(editedNow.Reason, editedNow.PayloadJson);
                    if (await RightLostInsideAsync(cs, token) is { } lostNow) throw new RefusedInsideException(lostNow, AuditPayload.Reason(lostNow));
                    writingOwnRows = true;
                    applied = applied with { AppliedDiff = actual };
                    // A revert marks its original Reverted in the same write (ADR 0009 §1): both or neither.
                    if (cs.RevertOf is { } originalId)
                    {
                        var original = await store.GetAsync(originalId, token);
                        if (original is not { Status: ChangeSetStatus.Applied })
                            throw new VetoableException($"{originalId} is no longer applied; this revert cannot be applied.");
                        var reverted = original with { Version = original.Version + 1, Status = ChangeSetStatus.Reverted, StatusReason = $"Taken back by {cs.Id}." };
                        var revertAudit = Audit(original.Id, "Reverted", by, AuditPayload.By(cs.Id));
                        if (!await store.TryUpdateAsync(reverted, original.Version, revertAudit, [ChangeSetEvent.For(reverted, revertAudit)], token)) return false;
                        // Taking back a revert puts its own original in force again (sprint 3 retro S3-8).
                        if (original.RevertOf is { } firstId && await store.GetAsync(firstId, token) is { Status: ChangeSetStatus.Reverted } first)
                        {
                            var reinstated = first with { Version = first.Version + 1, Status = ChangeSetStatus.Applied, StatusReason = $"In force again: {original.Id} was taken back by {cs.Id}." };
                            var reinstateAudit = Audit(first.Id, "Reinstated", by, AuditPayload.By(cs.Id));
                            if (!await store.TryUpdateAsync(reinstated, first.Version, reinstateAudit, [ChangeSetEvent.For(reinstated, reinstateAudit)], token)) return false;
                        }
                    }
                    var audit = Audit(cs.Id, "Applied", by, AuditPayload.Applied(cs.Fingerprint, actual));
                    return await store.TryUpdateAsync(applied, cs.Version, audit, [ChangeSetEvent.For(applied, audit)], token);
                },
                ct, now => moved = now);
        }
        catch (ConcurrencyConflictException) { throw; }
        catch (WrittenByNewerVersionException) { throw; } // found inside the transaction: rolled back, nothing recorded
        catch (RefusedInsideException refused) { return await MarkTerminal(cs, ChangeSetStatus.Failed, refused.Message, ct, refused.PayloadJson); } // nothing was written
        // Lost on the change's own row (a question's lock, ADR 0023): nothing was written, the app's data did not move - again.
        // Lost on the app's data (a concurrent write, A22): an attempt, so the next one re-reads that data later.
        catch (Exception ex) when (retryNow && writingOwnRows && TransientFailures.IsRaceLost(ex)) { throw new RaceLostException(); }
        catch (Exception ex) when (TransientFailures.IsTransient(ex) || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // A timeout inside the app (not our caller's cancellation) is transient too (final review 3, W2).
            // Nothing of the apply was written. The ChangeSet stays Approved with one more attempt counted (a versioned transition
            // with its own audit entry and event), or is given up after MaxApplyAttempts (B27, ADR 0005 §4).
            if ((await RecordAttemptAsync(cs, $"Could not be applied now ({ex.GetType().Name}).", ct)).Status == ChangeSetStatus.Failed)
                return (await Load(cs.Id, ct));
            claim.Until = null; // the write that scheduled the next attempt ended this one's claim
            throw new VetoableTransientException($"{cs.Id} could not be applied now; it stays approved and will be retried.", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only messages written for people are stored: the reason travels to approvers, events and agents (B8).
            var reason = ex is VetoableException or BusinessRuleException ? ex.Message : $"Unexpected error ({ex.GetType().Name}); see the application log.";
            return await MarkTerminal(cs with { ReasonForPeopleOnly = ex is VetoablePeopleOnlyException }, ChangeSetStatus.Failed, reason, ct);
        }

        return outcome switch
        {
            ApplyOutcome.Applied => applied,
            ApplyOutcome.FingerprintMismatch => await MarkTerminal(cs with { Moved = moved is null ? null : StatusReasons.FirstDifference(cs.Diff, moved) },
                ChangeSetStatus.Stale, StatusReasons.DataChanged, ct), // what moved is data, written per person (ADR 0021 §4)
            ApplyOutcome.Conflict => throw new ConcurrencyConflictException(cs.Id),
            _ => throw new InvalidOperationException(outcome.ToString()),
        };
    }

    public static readonly Principal SystemPrincipal = new("vetoable:system", "Vetoable", PrincipalKind.Service);

    private sealed class RefusedInsideException(string reason, string payloadJson) : Exception(reason)
    {
        public string PayloadJson => payloadJson;
    }

    /// <summary>
    /// Whether the stored suggestion is not the one its chain describes (the comparison a verify makes for one suggestion, ADR 0029
    /// §9): the sentence for people and the Failed entry's payload, which names the elements; null when they agree.
    /// </summary>
    private async Task<(string Reason, string PayloadJson)?> NotTheLogsAsync(ChangeSet cs, CancellationToken ct)
    {
        var problems = AuditVerifier.Verify(cs, await store.GetAuditAsync(cs.Id, ct)).Problems;
        if (problems.Count == 0) return null;
        // An event or a hash version this build does not know is not tampering: a newer version wrote it (and the app was rolled
        // back). Nothing is decided and nothing is written: the suggestion stays exactly as it is for a version that knows it.
        if (problems.All(p => p.Code is AuditProblem.UnknownEvent or AuditProblem.UnknownVersion)) throw new WrittenByNewerVersionException(cs.Id);
        var elements = problems.Select(p => p.Element ?? p.Code).Distinct().ToList();
        var reason = StatusReasons.NotWhatTheLogSays(elements);
        return (reason, AuditPayload.Mismatch(reason, elements));
    }

    /// <summary>
    /// R8, and what an approval stands for (ADR 0029 §6): the sentence for the first thing that no longer holds, or null. The author
    /// may still propose the action; every approval that counts is still for this diff and from someone who may still approve it.
    /// </summary>
    private async Task<string?> RightLostAsync(ChangeSet cs, CancellationToken ct)
    {
        if (ApprovalEvidence.ForAnotherDiff(cs) is { } other) return StatusReasons.ApprovedAnotherChange(other.ApproverId);
        if (!await MayProposeAsync(cs.Author, cs.Action, cs.RevertOf, ct)) return StatusReasons.AuthorLostRight;
        foreach (var approval in cs.Approvals.Where(a => a.Decision == Decision.Approve))
            if (!await MayApproveAsync(Principal.Human(approval.ApproverId), cs, ct)) return StatusReasons.ApproverLostRight(approval.ApproverId);
        return null;
    }

    private static readonly AsyncLocal<bool> InsideApply = new();

    private async Task<string?> RightLostInsideAsync(ChangeSet cs, CancellationToken ct)
    {
        InsideApply.Value = true; // for this flow only: it ends with this method
        return await RightLostAsync(cs, ct);
    }

    /// <summary>
    /// A question to the host's authorizer. Asked while the apply transaction is open, it is not the action's work, so the run's
    /// own marker is put aside for the call (ADR 0018 does not stop it) and nothing else: the host's own ambient state - the HTTP
    /// context, a tenant, the culture - is there as in any other call. Vetoable's own reads stay on the apply's connection.
    /// </summary>
    private Task<bool> Host(Func<Task<bool>> question) =>
        InsideApply.Value && OutsideRun is { } outside ? outside(question) : question();

    /// <summary>
    /// How the applier's host steps outside its run for that one question. Internal, set by Vetoable's own registration and by
    /// nothing else: no public type and nothing in the app's container gives an action a way out of its run's guards.
    /// </summary>
    internal Func<Func<Task<bool>>, Task<bool>>? OutsideRun { get; set; }

    /// <summary>
    /// The sweeper could not move this Approved ChangeSet (an exception outside apply's own handling, e.g. a user directory that
    /// throws): one more attempt is recorded, and after MaxApplyAttempts it is Failed, so one ChangeSet never blocks others (W1).
    /// </summary>
    public async Task<ChangeSet> RecordFailedAttemptAsync(Guid id, Exception ex, CancellationToken ct = default)
    {
        var cs = await Load(id, ct);
        if (cs.Status != ChangeSetStatus.Approved || ex is WrittenByNewerVersionException) return cs; // a newer version's suggestion is left alone, never counted toward giving up
        // Only the runner that holds the apply writes an attempt (ADR 0032). This write moves the version, and a new version ends
        // whatever claim is on the row: written beside a runner that is inside the method, it would take that runner's claim
        // away, make it lose its last write and have the method run again. So: claim first; if someone has it, it is theirs.
        var claim = new ApplyClaim { Read = cs };
        if (store is IApplyClaims claims && (claim.Until = await TryClaimAsync(claims, cs, ct)) is null) return cs;
        try { return await RecordAttemptAsync(cs with { ReasonForPeopleOnly = true }, $"Unexpected error ({ex.GetType().Name}); see the application log.", ct); }
        catch (Exception) { await GiveBackAsync(id, claim); throw; } // nothing was written: not held for the rest of the claim's time
    }

    private async Task<ChangeSet> RecordAttemptAsync(ChangeSet cs, string reason, CancellationToken ct)
    {
        var attempts = cs.Attempts + 1;
        if (attempts >= _options.MaxApplyAttempts)
            return await MarkTerminal(cs with { Attempts = attempts }, ChangeSetStatus.Failed, StatusReasons.GaveUp(attempts, reason), ct);
        var retry = cs with
        {
            Version = cs.Version + 1, Attempts = attempts, ApplyRequested = true, StatusReason = reason,
            NextAttemptAtUtc = clock.UtcNow + TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, attempts))),
        };
        await WriteRecordAsync(retry, cs.Version, "ApplyRetryScheduled", SystemPrincipal, AuditPayload.Retry(attempts, reason), ct);
        return retry;
    }
}
