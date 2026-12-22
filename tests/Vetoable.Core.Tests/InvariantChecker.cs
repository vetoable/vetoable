namespace Vetoable.Core.Tests;

/// <summary>Rules from the design as executable checks, run after every scenario.</summary>
public static class InvariantChecker
{
    public static async Task AssertAllAsync(Harness h)
    {
        var all = h.Store.All();
        var audit = await h.Store.GetAuditAsync(default);

        foreach (var cs in all)
        {
            var approvers = cs.Approvals.Where(a => a.Decision == Decision.Approve).Select(a => a.ApproverId).ToList();

            if (cs.Status is ChangeSetStatus.Applied or ChangeSetStatus.Approved)
            {
                // R1: enough approvals.
                Assert.True(approvers.Count >= cs.RequiredApprovals, $"R1 violated for {cs.Id}");
            }
            // R2: no self approval, no duplicate approver, never an agent.
            Assert.DoesNotContain(cs.Author.Id, approvers);
            Assert.Equal(approvers.Count, approvers.Distinct().Count());
            Assert.DoesNotContain(Harness.Agent.Id, approvers);

            // R5 + R7: one audit entry per version; ADR 0005: one event per version, ids "{id}:{version}".
            Assert.Equal(cs.Version, audit.Count(e => e.ChangeSetId == cs.Id));
            var events = h.Store.Events.Where(e => e.Subject == cs.Id).Select(e => e.Id).ToList();
            Assert.Equal(Enumerable.Range(1, (int)cs.Version).Select(v => $"{cs.Id}:{v}"), events.Order(StringComparer.Ordinal).OrderBy(e => e.Length));
        }

        // R3/R4: every Applied ChangeSet mutated the domain exactly once, nothing else did; a Reverted one was applied once too
        // (its revert is a ChangeSet of its own, ADR 0009).
        Assert.Equal(all.Count(c => c.Status is ChangeSetStatus.Applied or ChangeSetStatus.Reverted), h.Domain.AppliedMutations);

        // R7: audit hash chain intact.
        Assert.Null(AuditChain.FindBreak(audit));
    }
}
