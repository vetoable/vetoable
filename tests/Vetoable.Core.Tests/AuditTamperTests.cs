namespace Vetoable.Core.Tests;

/// <summary>R7: every kind of change to the audit is detected (these kill the mutants that survived the retro).</summary>
public class AuditTamperTests
{
    private static async Task<(Harness H, ChangeSet Cs, List<AuditEntry> Audit)> Applied()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Jordan);
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        return (h, cs, (await h.Store.GetAuditAsync(default)).ToList());
    }

    [Fact]
    public async Task Intact_audit_verifies()
    {
        var (_, cs, audit) = await Applied();
        Assert.Equal(ChangeSetStatus.Applied, cs.Status);
        Assert.Null(AuditChain.Verify(cs, audit));
    }

    [Fact]
    public async Task Changed_payload_is_detected()
    {
        var (_, cs, audit) = await Applied();
        audit[1] = audit[1] with { PayloadJson = """{"reason":"edited"}""" };
        Assert.NotNull(AuditChain.Verify(cs, audit));
    }

    [Fact]
    public async Task Changed_actor_or_time_is_detected()
    {
        var (_, cs, audit) = await Applied();
        Assert.NotNull(AuditChain.Verify(cs, audit.Select((a, i) => i == 0 ? a with { ActorId = "someone-else" } : a).ToList()));
        Assert.NotNull(AuditChain.Verify(cs, audit.Select((a, i) => i == 0 ? a with { AtUtc = a.AtUtc.AddSeconds(1) } : a).ToList()));
    }

    [Fact]
    public async Task Renumbered_entry_is_detected()
    {
        var (_, cs, audit) = await Applied();
        audit[^1] = audit[^1] with { Seq = audit[^1].Seq + 1000 }; // stays last: only the hash can tell
        Assert.NotNull(AuditChain.Verify(cs, audit));
    }

    [Fact]
    public async Task Broken_link_is_detected_even_if_the_hash_is_recomputed()
    {
        var (_, cs, audit) = await Applied();
        var e = audit[2];
        var relinked = e with { PrevHash = AuditChain.Genesis };
        relinked = relinked with { Hash = AuditChain.Hash(relinked.PrevHash, e.Seq, new AuditDraft(e.ChangeSetId, e.Event, e.ActorId, e.AtUtc, e.PayloadJson)) };
        audit[2] = relinked;
        Assert.NotNull(AuditChain.Verify(cs, audit));
    }

    [Fact]
    public async Task Wrong_stored_link_is_detected_even_when_the_hash_still_matches()
    {
        var (_, cs, audit) = await Applied();
        audit[^1] = audit[^1] with { PrevHash = "forged" };
        Assert.NotNull(AuditChain.Verify(cs, audit));
    }

    [Fact]
    public async Task Deleted_last_entries_are_detected_B31()
    {
        var (_, cs, audit) = await Applied();
        Assert.NotNull(AuditChain.Verify(cs, audit.Take(audit.Count - 1).ToList()));
    }
}
