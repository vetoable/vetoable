namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0029 §9: an entry a later version wrote (an event or a hash version this build does not know) is not tampering. Apply
/// refuses to act and changes nothing, so the suggestion is still there, untouched, for a version that knows it. Tampering
/// proper still ends as Failed.
/// </summary>
public class NewerVersionTests
{
    /// <summary>An approved suggestion to whose chain "a later version" appended one well-formed, correctly hashed entry that moved a version.</summary>
    private static async Task<(Harness H, ChangeSetService Service, ChangeSet Stored, EditedChanges Store)> WithAnEntryOfALaterVersion(Func<AuditEntry, AuditEntry>? rewrite = null)
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 5m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var later = cs with { Version = cs.Version + 1 };
        Assert.True(await h.Store.TryUpdateAsync(later, cs.Version, new AuditDraft(cs.Id, "ApprovalNoted", "priya", h.Clock.UtcNow, "{\"note\":\"from 0.2\"}"), [], default));
        Assert.Null(AuditChain.FindBreak(await h.Store.GetAuditAsync(cs.Id, default))); // well-formed and correctly hashed
        var store = new EditedChanges(h.Store);
        var service = new ChangeSetService(store, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h.Profiles);
        return (h, service, later, store);
    }

    [Fact]
    public async Task An_event_this_version_does_not_know_stops_the_apply_and_changes_nothing()
    {
        var (h, service, later, _) = await WithAnEntryOfALaterVersion();
        var before = (await h.Store.GetAuditAsync(default)).ToList();

        var ex = await Assert.ThrowsAsync<WrittenByNewerVersionException>(() => service.ApplyAsync(later.Id, Harness.Priya));
        Assert.Equal($"Suggestion {later.Id} was written by a newer version of Vetoable, or it was edited; nothing was changed. Update Vetoable to act on it.", ex.Message);
        await Assert.ThrowsAsync<WrittenByNewerVersionException>(() => service.ApplyAsync(later.Id)); // the sweeper's way in
        for (var i = 0; i < 10; i++) // and what the sweeper does with an exception: more often than MaxApplyAttempts
            Assert.Equal(later, await service.RecordFailedAttemptAsync(later.Id, ex));

        // Before: Failed for good, with a Failed entry - frozen into every suggestion a later version had touched.
        Assert.Equal(later, await h.Store.GetAsync(later.Id, default)); // the same version, Approved, no attempt counted
        Assert.Equal(ChangeSetStatus.Approved, later.Status);
        Assert.Equal(before, await h.Store.GetAuditAsync(default)); // not one entry written
        Assert.Equal(0, h.Domain.AppliedMutations);

        var verify = AuditVerifier.Verify(later, await h.Store.GetAuditAsync(later.Id, default));
        Assert.Equal(AuditProblem.UnknownEvent, Assert.Single(verify.Problems).Code); // said as what it is, not as a changed suggestion
        Assert.Null(verify.FirstBroken);
    }

    [Fact]
    public async Task A_version_that_knows_the_event_finds_the_suggestion_as_it_was_left_and_applies_it()
    {
        var (h, service, later, _) = await WithAnEntryOfALaterVersion();
        await Assert.ThrowsAsync<WrittenByNewerVersionException>(() => service.ApplyAsync(later.Id, Harness.Priya));
        Assert.Equal(later, await h.Store.GetAsync(later.Id, default)); // exactly as the later version left it
        // The later version, stood in for by a service whose log reads that entry as an event it knows (a version moved, the status kept).
        var knows = new EditedLog(h.Store)
        {
            Edit = l => l.Select(e => e.Event != "ApprovalNoted" ? e : e with
            {
                Event = "ApplyRetryScheduled",
                Hash = AuditChain.Hash(e.PrevHash, e.Seq, new AuditDraft(e.ChangeSetId, "ApplyRetryScheduled", e.ActorId, e.AtUtc, e.PayloadJson)),
            }).ToList(),
        };
        var newer = new ChangeSetService(knows, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h.Profiles);
        Assert.Equal(ChangeSetStatus.Applied, (await newer.ApplyAsync(later.Id, Harness.Priya)).Status);
        Assert.Equal(5m, h.Domain.Get(1).Refunded);
    }

    [Fact]
    public async Task A_hash_version_this_build_does_not_know_is_left_alone_the_same_way()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 5m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var log = new EditedLog(h.Store) { Edit = l => l.Select(e => e.Event == "Approved" ? e with { HashVersion = 3 } : e).ToList() };
        var service = new ChangeSetService(log, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h.Profiles);
        await Assert.ThrowsAsync<WrittenByNewerVersionException>(() => service.ApplyAsync(cs.Id, Harness.Priya));
        Assert.Equal(cs, await h.Store.GetAsync(cs.Id, default));
        Assert.Equal(0, h.Domain.AppliedMutations);
    }

    [Fact]
    public async Task Tampering_still_ends_as_failed_with_or_without_an_entry_of_a_later_version_beside_it()
    {
        // The row edited, no unknown entry: tampering.
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 5m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var store = new EditedChanges(h.Store) { Edit = c => c with { RequiredApprovals = 5 } };
        var service = new ChangeSetService(store, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h.Profiles);
        var failed = await service.ApplyAsync(cs.Id, Harness.Priya);
        Assert.Equal((ChangeSetStatus.Failed, "record-mismatch"), (failed.Status, StatusReasons.Of(failed)!.Value.Code));

        // An entry edited (its hash no longer fits) in a chain that also has a later version's entry: the edit decides.
        var (h2, _, later, _) = await WithAnEntryOfALaterVersion();
        var log = new EditedLog(h2.Store) { Edit = l => l.Select(e => e.Event == "Approved" ? e with { ActorId = "marcus" } : e).ToList() };
        var onLog = new ChangeSetService(log, h2.Domain, h2.Domain, new DefaultApprovalPolicy(), h2.Auth, h2.Domain, h2.Clock, new VetoableOptions { AutoApplyOnFinalApproval = false }, h2.Profiles);
        Assert.Equal(ChangeSetStatus.Failed, (await onLog.ApplyAsync(later.Id, Harness.Priya)).Status);
        Assert.Equal(0, h2.Domain.AppliedMutations);
    }
}
