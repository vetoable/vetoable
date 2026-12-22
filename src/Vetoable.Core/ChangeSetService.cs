namespace Vetoable;

/// <summary>
/// The single writer of ChangeSets. Every transition is CAS on Version and is audited in the same write.
/// </summary>
public sealed partial class ChangeSetService(
    IChangeSetStore store,
    IDryRunner dryRunner,
    IApplier applier,
    IApprovalPolicy policy,
    IVetoableAuthorizer authorizer,
    IActionCatalog catalog,
    IVetoableClock clock,
    VetoableOptions? options = null,
    AgentProfiles? agentProfiles = null,
    SemanticModel? semanticModel = null,
    IRowScopeCheck? rowScopes = null,
    IRevertPlanner? revertPlanner = null,
    IPackageEntityMap? packageEntities = null)
{
    /// <summary>Reading a package's own rows (ADR 0026 point 6): in one change, by that action's right and the resource its call names (point 19).</summary>
    private IVetoableAuthorizer ReadsFor(ChangeSet cs) => PackageAwareAuthorizer.Wrap(authorizer, packageEntities, cs.Action);
    private readonly VetoableOptions _options = InItsEnvironment(options ?? new VetoableOptions());
    private readonly PermissionGate _gate = new(authorizer, agentProfiles ?? new AgentProfiles());

    public PermissionGate Permissions => _gate;

    public VetoableOptions Options => _options;

    /// <summary>Self-approval is for Development only (ADR 0029 §7): with the switch on anywhere else there is no service, so no path around it.</summary>
    private static VetoableOptions InItsEnvironment(VetoableOptions o) => (o.SelfApprovalRefusal ?? o.ApplyLeaseRefusal) is { } refusal ? throw new InvalidOperationException(refusal) : o;

    /// <summary>
    /// Undo (ADR 0009): a person who may approve the original proposes a new ChangeSet that takes it back. It needs at least the
    /// original's approvals; when it is applied the original becomes Reverted in the same write.
    /// </summary>
    /// <summary>Why this change could not be taken back now, or null (ADR 0016 §18): the planner's own rule, asked before a click.</summary>
    public string? CannotTakeBack(ChangeSet original) => revertPlanner is null ? TakeBackCodes.NotSetUp : revertPlanner.CannotTakeBack(original);

    public async Task<ChangeSet> ProposeRevertAsync(Guid originalId, Principal by, CancellationToken ct = default, long? expectedVersion = null)
    {
        var original = await Load(originalId, ct);
        EnsureVersion(original, expectedVersion);
        if (by.Kind != PrincipalKind.Human || by.Actor is not null) throw new VetoableForbiddenException("Only people may take a change back.");
        if (await TakeBackDepthAsync(original, ct) >= MaxTakeBackDepth - 1) // its take-back would be past what the rule follows: said in words, not as a missing right
            throw new VetoableException($"This change has been taken back and restored {MaxTakeBackDepth - 1} times over. Vetoable follows no more; make the change again by hand.");
        // The rule of every decision: the right over the original and every row it changed (ADR 0006). Before, only the right was asked here.
        if (await CannotDecideAsync(by, original, "take back", ", so may not take it back.", ct) is { } refusal) throw new VetoableForbiddenException(refusal);
        if (original.IsTrial) throw new VetoableException("A trial suggestion is never applied, so there is nothing to take back.");
        EnsureStatus(original, ChangeSetStatus.Applied, "Revert");
        var planner = revertPlanner ?? throw new VetoableException(TakeBackCodes.Text(TakeBackCodes.NotSetUp, []));
        // The original is marked in the same write as the revert is inserted, by CAS on the version checked above: nothing slips
        // in between, and two people taking it back from one screen make one revert (ADR 0015 §5, review B-1).
        return await ProposeAsync(planner.Plan(original), by, InitiatorKind.Human, ct, revertOf: original.Id, minApprovals: original.RequiredApprovals,
            mark: (original, expectedVersion), options: new ProposeOptions { IsTrial = original.IsTrial });
    }

    /// <param name="options">What the server says about the suggestion: trial, the instructions of a run (ADR 0026 §5.4); set here and never changed.</param>
    public Task<ChangeSet> ProposeAsync(ActionCall action, Principal author, InitiatorKind initiator, CancellationToken ct = default, Guid? revertOf = null, ProposeOptions? options = null)
    {
        // A revert is proposed only through ProposeRevertAsync: people only, at least the original's approvals (ADR 0009 §1).
        if (revertOf is not null || action.ActionName == RevertAction.Name)
            throw new VetoableForbiddenException("Take a change back with ProposeRevertAsync.");
        return ProposeAsync(action, author, initiator, ct, revertOf, minApprovals: 0, options: options);
    }

    /// <summary>
    /// What a proposal would change, without storing anything (ADR 0013): the same checks and dry run as ProposeAsync. For a
    /// person to confirm "submit this for approval?" in a chat; the ChangeSet itself is only made by ProposeAsync.
    /// </summary>
    /// <exception cref="BusinessRuleException">The app's own rule refused the call: thrown as the action threw it, with its words for people, as from ProposeAsync.</exception>
    /// <exception cref="VetoableException">One of Vetoable's refusals (a right, an unknown action, a write it does not allow).</exception>
    public async Task<Diff> PreviewAsync(ActionCall action, Principal author, CancellationToken ct = default)
    {
        if (action.ActionName == RevertAction.Name) throw new VetoableForbiddenException("Take a change back with ProposeRevertAsync.");
        var (checkedAction, _) = await CheckedAsync(action, author, revertOf: null, ct);
        var diff = await dryRunner.DryRunAsync(checkedAction, author, ct);
        // A preview is made for an assistant's chat (ADR 0013): what the suggestion would be refused for is refused here already.
        await RefuseReadOnlyAsync(author, InitiatorKind.Human, diff, ct); // an assistant in the author decides here: a preview has no initiator
        return diff;
    }

    /// <summary>ADR 0033: an assistant's suggestion that would create, change or delete a row of a read-only entity is not made.</summary>
    private async Task RefuseReadOnlyAsync(Principal author, InitiatorKind initiator, Diff diff, CancellationToken ct)
    {
        if (await ReadOnlyRefusalAsync(author, initiator, diff, ct) is not { } refusal) return;
        throw refusal.ForPeopleOnly ? new VetoablePeopleOnlyException(refusal.Reason) : new VetoableForbiddenException(refusal.Reason);
    }

    /// <summary>
    /// What a proposal and its preview both check, in one place (review A-5): the catalog decides the action and its category
    /// (R1, R9), the code it was built for is the current one, and the author may propose it (R10: user ∩ agent profile).
    /// </summary>
    private async Task<(ActionCall Action, ActionDefinition Definition)> CheckedAsync(ActionCall action, Principal author, Guid? revertOf, CancellationToken ct)
    {
        var definition = catalog.Find(action.ActionName) ?? throw new VetoableException($"Unknown action '{action.ActionName}'.");
        if (action.SignatureHash != definition.SignatureHash)
            throw new VetoableException($"{action.ActionName} was built for another version of the code; build it again.");
        action = action with { Category = definition.Category };
        if (definition.PackageId is not null)
        {
            // An action of a package (ADR 0026 point 6): people only, decided by its named right; the host's CanProposeAsync is not asked.
            if (author.Kind != PrincipalKind.Human || author.Actor is not null) throw new VetoableForbiddenException($"{action.ActionName} is for people only: an agent may not propose it.");
            // The right is about what the action's argument says (ADR 0026 point 19), the action's name when it names none.
            if (definition.Right is not { } right) throw new VetoableForbiddenException($"{author.AuditId} may not propose {action.ActionName}.");
            if (catalog.ResourceOf(action) is null) throw new VetoableException($"{action.ActionName} needs the argument its right is about.");
            if (!await HoldsPackageRightAsync(author, action, right, ct)) throw new VetoableForbiddenException($"{author.AuditId} may not propose {action.ActionName}.");
            return (action, definition);
        }
        if (!await MayProposeAsync(author, action, revertOf, ct))
            throw new VetoableForbiddenException($"{author.AuditId} may not propose {action.ActionName}.");
        return (action, definition);
    }

    private async Task<ChangeSet> ProposeAsync(ActionCall action, Principal author, InitiatorKind initiator, CancellationToken ct, Guid? revertOf, int minApprovals,
        (ChangeSet Original, long? Expected)? mark = null, ProposeOptions? options = null)
    {
        (action, var definition) = await CheckedAsync(action, author, revertOf, ct);

        var diff = await dryRunner.DryRunAsync(action, author, ct);
        if (diff.IsEmpty) throw new VetoableException($"{action.ActionName} would change nothing.");
        await RefuseReadOnlyAsync(author, initiator, diff, ct); // ADR 0033: before anything is stored
        action = WithMoneyOfDirectEdit(action, diff); // ADR 0019 §4

        var requirement = policy.For(action, diff);
        var required = Math.Max(Math.Max(Math.Max(requirement.RequiredApprovals, definition.RequiredApprovals ?? 0), minApprovals), 1); // strictest wins
        var now = Now(); // one time for the suggestion and its Proposed entry
        var cs = new ChangeSet
        {
            Id = Guid.NewGuid(),
            Version = 1,
            Status = ChangeSetStatus.Pending,
            Author = author,
            Initiator = initiator,
            Action = action,
            Diff = diff,
            Fingerprint = DiffFingerprint.Compute(diff),
            RequiredApprovals = required,
            CreatedAtUtc = now,
            ExpiresAtUtc = now + requirement.TimeToLive,
            RevertOf = revertOf,
            Origin = options?.ToOrigin() ?? ChangeSetOrigin.None,
            ModelHash = semanticModel?.Hash,
        };
        var audit = Audit(cs.Id, "Proposed", author, AuditPayload.Proposed(cs), now); // the origin is in it only when there is one

        if (mark is not { Original: var original, Expected: var expected })
        {
            await store.InsertAsync(cs, audit, [ChangeSetEvent.For(cs, audit)], ct);
            dryRunner.Proposed(diff, cs.Id, reason => FailLateAsync(cs.Id, reason));
            return cs;
        }
        var marked = original with { Version = original.Version + 1 };
        var markAudit = Audit(original.Id, "RevertProposed", author, AuditPayload.By(cs.Id), now);
        if (!await store.TryInsertWithAsync(cs, audit, [ChangeSetEvent.For(cs, audit)], marked, original.Version, markAudit, [ChangeSetEvent.For(marked, markAudit)], ct))
        {
            var stored = await Load(original.Id, ct);
            throw expected is { } v ? new VersionMismatchException(original.Id, v, stored.Version) : new ConcurrencyConflictException(original.Id);
        }
        return cs;
    }

    /// <summary>
    /// The right to propose. The built-in revert is a right over the original: whoever may approve it (ADR 0009 §1), at propose
    /// and again at apply (R8). A compensation action is an ordinary action and needs the ordinary right.
    /// </summary>
    private async Task<bool> MayProposeAsync(Principal author, ActionCall action, Guid? revertOf, CancellationToken ct)
    {
        if (revertOf is { } originalId && action.ActionName == RevertAction.Name)
            return author.Kind == PrincipalKind.Human && author.Actor is null
                   && await store.GetAsync(originalId, ct) is { } original && await MayApproveAsync(author, original, ct);
        if (catalog.Find(action.ActionName) is { PackageId: not null, Right: { } right }) // at apply the author is asked again (R8), the same one question
            return await HoldsPackageRightAsync(author, action, right, ct);
        return await Host(() => _gate.CanProposeAsync(author, action, ct));
    }

    /// <summary>
    /// The ONE question for an action of a package, at propose, preview, approve's reading and apply (ADR 0026 point 29): is this a person acting alone who holds
    /// the action's named right for the resource this call names? The host's CanProposeAsync and CanApproveAsync are never asked about it: the host has never heard of it.
    /// </summary>
    private async Task<bool> HoldsPackageRightAsync(Principal person, ActionCall action, string right, CancellationToken ct) =>
        person.Kind == PrincipalKind.Human && person.Actor is null && catalog.ResourceOf(action) is { } resource
        && await Host(() => authorizer.CanAsync(person, right, resource, ct));

    /// <summary>
    /// The right to approve, reject or apply. A revert is a right over the original (ADR 0009 §1): who may approve the original,
    /// and for a compensation action also who may approve that action (retro S3-1).
    /// </summary>
    /// <summary>Whether the person may see every row the change touches or creates (ADR 0006); the UI asks before it offers the button.</summary>
    public async Task<bool> SeesEveryRowAsync(Principal person, ChangeSet cs, CancellationToken ct = default) =>
        (await HiddenRowsAsync(person, cs, ct)).Count == 0;

    /// <summary>
    /// The rows of this change (as applied, when it is) that the person's row scope leaves out: the one answer a list, a card and
    /// a button share. It is kept for the one read of the change it was asked for (the same <see cref="ChangeSet"/> object) and
    /// a second, never longer, so that a list asks the scope once per row, not once per use (ADR 0006 amendment).
    /// </summary>
    public async Task<IReadOnlySet<EntityChange>> HiddenRowsAsync(Principal person, ChangeSet cs, CancellationToken ct = default)
    {
        if (rowScopes is null) return Nothing;
        var memo = Memos.GetValue(cs, _ => new());
        var key = (person.Id, person.Kind, person.Actor?.Id); // a tuple: an id that holds a separator cannot be read as another person's
        var now = Environment.TickCount64;
        if (memo.TryGetValue(key, out var kept) && now - kept.At < MemoMs) return await kept.Hidden;
        var task = ComputeHiddenAsync(rowScopes, person, cs, ct);
        memo[key] = (now, task);
        try { return await task; }
        catch { memo.TryRemove(key, out _); throw; }
    }

    private static readonly IReadOnlySet<EntityChange> Nothing = new HashSet<EntityChange>();
    private const long MemoMs = 1000;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChangeSet, System.Collections.Concurrent.ConcurrentDictionary<(string Id, PrincipalKind Kind, string? Actor), (long At, Task<IReadOnlySet<EntityChange>> Hidden)>> Memos = new();

    private static async Task<IReadOnlySet<EntityChange>> ComputeHiddenAsync(IRowScopeCheck rows, Principal person, ChangeSet cs, CancellationToken ct)
    {
        var hidden = new HashSet<EntityChange>();
        foreach (var change in (cs.AppliedDiff ?? cs.Diff).Changes)
            if (!await rows.CanSeeChangeAsync(person, change, ct)) hidden.Add(change);
        return hidden;
    }

    /// <summary>
    /// THE RULE of who a suggestion is for (ADR 0006 and its amendments, docs/who-can-do-what.md "Who sees what"): the one who asked for
    /// it, or someone who may decide on it. Every place that shows a suggestion or says it exists asks here (the HTTP endpoints, the lists,
    /// the card, the audit of one suggestion, the events stream, questions, the review record's reasons, the Blazor component, the
    /// package seam), so there is one rule and not one per place.
    /// </summary>
    public async Task<bool> MaySeeAsync(Principal person, ChangeSet cs, CancellationToken ct = default) =>
        // About a person. An assistant - also one acting for the author, or for someone who may decide - is answered "no" here and through
        // IVetoableVisibility alike: it reads the status of its own suggestions through its own tool, with its rows cut to its person's scope.
        person.Actor is null && person.Kind != PrincipalKind.Agent
        && (IsAuthor(person, cs) || await CannotDecideAsync(person, cs, "see", ".", ct) is null);

    /// <summary>The one who asked: the author's subject, a person of the same kind (a customer or an agent with the person's id is not the author).</summary>
    public static bool IsAuthor(Principal person, ChangeSet cs) => cs.Author.Subject.Id == person.Id && cs.Author.Subject.Kind == person.Kind;

    /// <summary>
    /// The other half of the rule, and the one question behind every decision - approve, reject, apply, take back: does this person hold
    /// the right to approve the suggestion, and does their row scope hold every row it changes, deletes or creates? Null when both hold;
    /// else which one does not, in the words of the caller's verb. Someone it refuses does not see the suggestion either, unless they asked for it.
    /// </summary>
    private async Task<string?> CannotDecideAsync(Principal person, ChangeSet cs, string verb, string so, CancellationToken ct) =>
        !await MayApproveAsync(person, cs, ct) ? $"{person.Id} may not {verb} {cs.Id}."
        : !await SeesItsRowsAsync(person, cs, ct) ? $"{person.Id} cannot see every row this change touches{so}"
        : null;

    /// <summary>The rule as a yes or no, for what offers a decision before it is made: a button on a card, a name among "who may still approve".</summary>
    public async Task<bool> MayDecideAsync(Principal person, ChangeSet cs, CancellationToken ct = default) =>
        await CannotDecideAsync(person, cs, "decide on", ".", ct) is null;

    /// <summary>
    /// Every row of the suggestion and, for a take-back, every row of the suggestion it takes back (however deep): a take-back restores only
    /// some of the original's rows and names the original, so someone who does not see the original does not see its take-back either.
    /// An original that cannot be read leaves it hidden.
    /// </summary>
    internal async Task<bool> SeesItsRowsAsync(Principal person, ChangeSet cs, CancellationToken ct)
    {
        for (var depth = 0; depth < MaxTakeBackDepth; depth++)
        {
            if (!await SeesEveryRowAsync(person, cs, ct)) return false;
            if (cs.RevertOf is not { } originalId) return true;
            if (await store.GetAsync(originalId, ct) is not { } original) return false;
            cs = original;
        }
        return false;
    }

    public Task<bool> MayApproveAsync(Principal approver, ChangeSet cs, CancellationToken ct = default) => MayApproveAsync(approver, cs, MaxTakeBackDepth, ct);

    /// <summary>A take-back of a take-back of a ... is followed this many levels to its first original; deeper, nobody may decide on it and it says so.</summary>
    public const int MaxTakeBackDepth = 32;

    private async Task<bool> MayApproveAsync(Principal approver, ChangeSet cs, int levels, CancellationToken ct)
    {
        if (cs.RevertOf is not { } originalId) return await ApproveRightAsync(approver, cs, ct);
        // A revert of a revert is a right over the first original, however deep (recheck R1) - down to MaxTakeBackDepth, like the rows.
        if (levels <= 1 || await store.GetAsync(originalId, ct) is not { } original || !await MayApproveAsync(approver, original, levels - 1, ct)) return false;
        return cs.Action.ActionName == RevertAction.Name || await ApproveRightAsync(approver, cs, ct);
    }

    private async Task<int> TakeBackDepthAsync(ChangeSet cs, CancellationToken ct)
    {
        var depth = 0;
        for (; depth <= MaxTakeBackDepth && cs.RevertOf is { } id && await store.GetAsync(id, ct) is { } original; depth++) cs = original;
        return depth;
    }

    /// <summary>
    /// Who may approve: the host's authorizer, except for an action of a package, which its named right decides (ADR 0026 point 6): the
    /// host's CanApproveAsync knows nothing about it. Only a person acting alone ever holds a named right.
    /// </summary>
    private async Task<bool> ApproveRightAsync(Principal approver, ChangeSet cs, CancellationToken ct) =>
        catalog.Find(cs.Action.ActionName) is { PackageId: not null, Right: { } right }
            ? await HoldsPackageRightAsync(approver, cs.Action, right, ct) // the resource the call names (ADR 0026 points 19 and 29)
            : await Host(() => authorizer.CanApproveAsync(approver, cs, ct));

    private bool IsInstalled(ChangeSet cs) => cs.Action.ActionName == RevertAction.Name || catalog.Find(cs.Action.ActionName) is not null;

    /// <summary>An action that is no longer installed (its package was removed): the change still shows and can be rejected, withdrawn or left to expire.</summary>
    private void EnsureInstalled(ChangeSet cs)
    {
        if (!IsInstalled(cs))
            throw new VetoableException($"The action '{cs.Action.ActionName}' is no longer installed, so this cannot be approved or applied. It can still be rejected or withdrawn, or left to expire.");
    }


    /// <summary>
    /// Its dry run reached outside after it ended (ADR 0018 §5): nobody may approve a draft that tried to write outside. A
    /// change that still waits ends as failed with why; one already decided is left as it is.
    /// </summary>
    public async Task FailLateAsync(Guid id, string reason, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var cs = await Load(id, ct);
            if (cs.Status is not (ChangeSetStatus.Pending or ChangeSetStatus.Approved)) return;
            try { await MarkTerminal(cs, ChangeSetStatus.Failed, reason, ct); return; }
            catch (ConcurrencyConflictException) { } // an approval landed meanwhile: read again
        }
    }

    private async Task<ChangeSet> MarkTerminal(ChangeSet cs, ChangeSetStatus status, string reason, CancellationToken ct, string? payloadJson = null)
    {
        var next = cs with { Version = cs.Version + 1, Status = status, StatusReason = reason };
        await WriteRecordAsync(next, cs.Version, status.ToString(), SystemPrincipal, payloadJson ?? AuditPayload.Reason(reason), ct);
        return next;
    }

    private void EnsureCanDecide(ChangeSet cs, Principal p)
    {
        if (p.Kind != PrincipalKind.Human || p.Actor is not null) // R2: never an agent, not even on someone's behalf
            throw new VetoableForbiddenException("Only humans may approve or reject.");
        if (ApprovalEvidence.IsAuthor(cs, p.Id) && !_options.AllowSelfApprovalInDevelopment) // R2
            throw new VetoableForbiddenException("The author may not decide on own ChangeSet.");
    }

    private bool IsExpired(ChangeSet cs) => clock.UtcNow >= cs.ExpiresAtUtc;

    /// <summary>An expired ChangeSet cannot collect approvals: it is moved to Expired and the caller is told (TTL is a rule, not a hint).</summary>
    private async Task EnsureNotExpired(ChangeSet cs, CancellationToken ct, string transition)
    {
        if (!IsExpired(cs)) return;
        await MarkTerminal(cs, ChangeSetStatus.Expired, StatusReasons.Expired, ct);
        throw new InvalidTransitionException(cs.Id, ChangeSetStatus.Expired, transition);
    }

    private static void EnsureVersion(ChangeSet cs, long? expected)
    {
        if (expected is { } v && cs.Version != v) throw new VersionMismatchException(cs.Id, v, cs.Version);
    }

    private static void EnsureStatus(ChangeSet cs, ChangeSetStatus expected, string transition)
    {
        if (cs.Status != expected) throw new InvalidTransitionException(cs.Id, cs.Status, transition);
    }

    private async Task<ChangeSet> Load(Guid id, CancellationToken ct) =>
        await store.GetAsync(id, ct) ?? throw new VetoableException($"ChangeSet {id} not found.");

    /// <param name="applyHeldUntil">With the write, the claim on the apply that follows it (ADR 0032); the store is then an <see cref="IApplyClaims"/>.</param>
    private async Task Write(ChangeSet next, long expectedVersion, string evt, Principal actor, string payloadJson, CancellationToken ct, DateTimeOffset? at = null,
        DateTimeOffset? applyHeldUntil = null)
    {
        var audit = Audit(next.Id, evt, actor, payloadJson, at);
        IReadOnlyList<ChangeSetEvent> events = [ChangeSetEvent.For(next, audit)];
        var written = applyHeldUntil is { } until
            ? await ((IApplyClaims)store).TryUpdateAndClaimApplyAsync(next, expectedVersion, audit, events, until, ct)
            : await store.TryUpdateAsync(next, expectedVersion, audit, events, ct);
        if (!written) throw new ConcurrencyConflictException(next.Id);
    }

    /// <param name="payloadJson">From <see cref="AuditPayload"/>: the text is hashed, so it is never a serializer's choice (ADR 0029 §5).</param>
    /// <param name="at">The time of the transition when something else carries it too (an approval, the suggestion's creation); else now.</param>
    private AuditDraft Audit(Guid id, string evt, Principal actor, string payloadJson, DateTimeOffset? at = null) =>
        new(id, evt, actor.AuditId, at ?? Now(), payloadJson);

    /// <summary>The clock in whole microseconds: every database keeps that much, and the audit hash covers the time, so it must round-trip exactly (B32).</summary>
    private DateTimeOffset Now() { var t = clock.UtcNow; return new(t.Ticks - t.Ticks % 10, t.Offset); }

    /// <summary>The approvals that count now (ADR 0029 §6): the author's own only with the development mark and the switch still on.</summary>
    private IReadOnlyList<Approval> Counted(ChangeSet cs) => ApprovalEvidence.Counted(cs, _options.AllowSelfApprovalInDevelopment);
}
