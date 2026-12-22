namespace Vetoable.Core.Tests;

/// <summary>ADR 0029 §1, §4: the audit hash has a version; version 2 cannot be made to collide across fields; a chain may be mixed, never go back.</summary>
public class AuditHashVersionTests
{
    private static readonly Guid Id = Guid.Parse("5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01");
    private static readonly DateTimeOffset At = new(2027, 1, 12, 9, 0, 0, TimeSpan.Zero);

    private static AuditEntry Entry(int version, long seq, string prev, string evt, string actor, string payload = "{}")
    {
        var d = new AuditDraft(Id, evt, actor, At.AddSeconds(seq), payload);
        return new AuditEntry(seq, Id, evt, actor, d.AtUtc, payload, prev, AuditChain.Hash(version, prev, seq, d)) { HashVersion = version };
    }

    [Fact]
    public void Two_entries_that_differ_only_in_where_one_field_ends_collide_under_version_1_and_not_under_version_2()
    {
        // The actor comes from the host and may hold "|": the event and the actor of one entry read as another entry's.
        var a = new AuditDraft(Id, "Approved", "sam|x", At, "{}");
        var b = new AuditDraft(Id, "Approved|sam", "x", At, "{}");
        Assert.Equal(AuditChain.Hash(1, AuditChain.Genesis, 1, a), AuditChain.Hash(1, AuditChain.Genesis, 1, b)); // the weakness (finding 6)
        Assert.NotEqual(AuditChain.Hash(2, AuditChain.Genesis, 1, a), AuditChain.Hash(2, AuditChain.Genesis, 1, b));
        Assert.NotEqual(AuditChain.Hash(AuditChain.Genesis, 1, a), AuditChain.Hash(AuditChain.Genesis, 1, b)); // what is written today

        // The actor and the payload, and a quote that tries to close a field of the canonical array.
        var c = new AuditDraft(Id, "Approved", "sam", At, "x|{}");
        var d = new AuditDraft(Id, "Approved", "sam|" + CanonicalTimeOf(At) + "|x", At, "{}");
        Assert.NotEqual(AuditChain.Hash(2, AuditChain.Genesis, 1, c), AuditChain.Hash(2, AuditChain.Genesis, 1, d));
        var e = new AuditDraft(Id, "Approved", "sam\",\"" + CanonicalTimeOf(At) + "\",\"x", At, "{}");
        var f = new AuditDraft(Id, "Approved", "sam", At, "x");
        Assert.NotEqual(AuditChain.HashedText(2, AuditChain.Genesis, 1, e), AuditChain.HashedText(2, AuditChain.Genesis, 1, f));
        Assert.NotEqual(AuditChain.Hash(2, AuditChain.Genesis, 1, e), AuditChain.Hash(2, AuditChain.Genesis, 1, f));
    }

    private static string CanonicalTimeOf(DateTimeOffset at) => CanonicalText.Time(at);

    [Fact]
    public void A_chain_of_version_1_entries_followed_by_version_2_entries_verifies()
    {
        var first = Entry(1, 1, AuditChain.Genesis, "Proposed", "sam");
        var second = Entry(1, 2, first.Hash, "ApprovalAdded", "priya");
        var third = Entry(2, 3, second.Hash, "Approved", "marcus");
        var fourth = Entry(2, 4, third.Hash, "Applied", "marcus");
        Assert.Null(AuditChain.FindBreak([first, second, third, fourth]));
        Assert.Null(AuditChain.Check(third, second.Hash, 1));
    }

    [Fact]
    public void An_entry_that_claims_the_wrong_version_fails_either_way()
    {
        var first = Entry(2, 1, AuditChain.Genesis, "Proposed", "sam");
        var second = Entry(2, 2, first.Hash, "Approved", "priya");
        Assert.Null(AuditChain.FindBreak([first, second]));
        Assert.Equal(1, AuditChain.FindBreak([first with { HashVersion = 1 }, second])); // hashed by 2, says 1
        var old = Entry(1, 1, AuditChain.Genesis, "Proposed", "sam");
        Assert.Null(AuditChain.FindBreak([old]));
        Assert.Equal(1, AuditChain.FindBreak([old with { HashVersion = 2 }])); // hashed by 1, says 2
        Assert.Equal(AuditProblem.EntryChanged, AuditChain.Check(old with { HashVersion = 2 }, AuditChain.Genesis, 0));
    }

    [Fact]
    public void A_version_1_entry_after_a_version_2_entry_is_refused_and_so_is_a_version_nobody_knows()
    {
        var first = Entry(2, 1, AuditChain.Genesis, "Proposed", "sam");
        var back = Entry(1, 2, first.Hash, "Approved", "priya"); // a correct version 1 hash: the weaker rule, used for a new entry
        Assert.Equal(2, AuditChain.FindBreak([first, back]));
        Assert.Equal(AuditProblem.VersionWentBack, AuditChain.Check(back, first.Hash, 2));
        Assert.Equal(AuditProblem.UnknownVersion, AuditChain.Check(first with { HashVersion = 3 }, AuditChain.Genesis, 0));
        Assert.Equal(AuditProblem.UnknownVersion, AuditChain.Check(first with { HashVersion = 0 }, AuditChain.Genesis, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AuditChain.Hash(3, AuditChain.Genesis, 1, new AuditDraft(Id, "Proposed", "sam", At, "{}")));
        Assert.Equal(2, AuditChain.Current);
    }

    [Fact]
    public async Task The_verifier_names_the_version_problems_and_every_new_entry_is_version_2()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        cs = await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        var chain = await h.Store.GetAuditAsync(cs.Id, default);
        Assert.All(chain, e => Assert.Equal(AuditChain.Current, e.HashVersion));
        Assert.True(AuditVerifier.Verify(cs, chain).Intact);

        var unknown = AuditVerifier.Verify(cs, [chain[0], chain[1] with { HashVersion = 9 }]);
        Assert.Equal((AuditProblem.UnknownVersion, chain[1].Seq), (Assert.Single(unknown.Problems).Code, unknown.FirstBroken));
        var d = new AuditDraft(cs.Id, chain[1].Event, chain[1].ActorId, chain[1].AtUtc, chain[1].PayloadJson);
        var back = chain[1] with { HashVersion = 1, Hash = AuditChain.Hash(1, chain[1].PrevHash, chain[1].Seq, d) };
        Assert.Equal(AuditProblem.VersionWentBack, Assert.Single(AuditVerifier.Verify(cs, [chain[0], back]).Problems).Code);
        Assert.Equal(AuditProblem.EntryChanged, Assert.Single(AuditVerifier.Verify(cs, [chain[0] with { HashVersion = 1 }, chain[1]]).Problems).Code); // says 1, hashed by 2
    }

    [Fact]
    public async Task The_payloads_are_written_in_one_pinned_shape()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent,
            options: new ProposeOptions { IsTrial = true, RunId = "r\"1", Instructions = [new InstructionRef("lessons", "l-1", 3)] });
        var plain = await h.Service.ProposeAsync(h.Domain.Refund(2, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(plain.Id, Harness.Priya, "ok | \"fine\" café");
        var applied = await h.Service.ApplyAsync(plain.Id, Harness.Priya);
        var rejected = await h.Service.ProposeAsync(h.Domain.Refund(3, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.RejectAsync(rejected.Id, Harness.Priya, "no");
        var withdrawn = await h.Service.ProposeAsync(h.Domain.Refund(4, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        await h.Service.WithdrawAsync(withdrawn.Id, Harness.Agent);
        async Task<string[]> Payloads(Guid id) => (await h.Store.GetAuditAsync(id, default)).Select(e => e.PayloadJson).ToArray();

        var args = AuditPayload.ArgumentsHash(cs.Action.ArgumentsJson);
        Assert.Equal($"{{\"actionName\":\"refunds.small\",\"signatureHash\":\"sig-v1\",\"argumentsHash\":\"{args}\",\"fingerprint\":\"{cs.Fingerprint}\",\"record\":\"{DiffFingerprint.RecordOf(cs.Diff)}\","
                     + "\"requiredApprovals\":1,\"expiresAtUtc\":\"2027-03-08T12:00:00.000000Z\",\"modelHash\":null,\"revertOf\":null,\"initiator\":\"Agent\","
                     + "\"origin\":{\"isTrial\":true,\"instructions\":[{\"source\":\"lessons\",\"id\":\"l-1\",\"version\":3}],\"runId\":\"r\\\"1\",\"trigger\":null,\"causedBy\":null}}",
            (await Payloads(cs.Id))[0]);
        var said = await Payloads(plain.Id);
        Assert.DoesNotContain("origin", said[0]); // only when there is one
        Assert.EndsWith("\"modelHash\":null,\"revertOf\":null,\"initiator\":\"Agent\"}", said[0]);
        Assert.Equal($"{{\"reason\":\"ok | \\\"fine\\\" café\",\"fingerprint\":\"{plain.Fingerprint}\",\"selfApprovalInDevelopment\":false}}", said[1]);
        Assert.Equal($"{{\"fingerprint\":\"{plain.Fingerprint}\",\"appliedRecord\":\"{DiffFingerprint.RecordOf(applied.AppliedDiff!)}\"}}", said[2]);
        Assert.Equal($"{{\"reason\":\"no\",\"fingerprint\":\"{rejected.Fingerprint}\",\"selfApprovalInDevelopment\":false}}", (await Payloads(rejected.Id))[1]);
        Assert.Equal("{}", (await Payloads(withdrawn.Id))[1]);
        Assert.Equal("{\"reason\":\"why\"}", AuditPayload.Reason("why"));
        Assert.Equal("{\"attempts\":2,\"reason\":\"later\"}", AuditPayload.Retry(2, "later"));
        Assert.Equal("{\"by\":\"5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01\"}", AuditPayload.By(Id));
        Assert.Equal("{\"questionId\":\"5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01\"}", AuditPayload.Question(Id));
        // A reader finds a member by its version 2 name in an entry of either version.
        Assert.Equal("abc", AuditPayload.Text("{\"Fingerprint\":\"abc\"}", "fingerprint"));
        Assert.Equal("abc", AuditPayload.Text("{\"fingerprint\":\"abc\"}", "fingerprint"));
        Assert.Equal(2, AuditPayload.Whole("{\"RequiredApprovals\":2}", "requiredApprovals"));
        Assert.Null(AuditPayload.Text("not json", "reason"));
        Assert.Null(AuditPayload.Text("[1]", "reason"));
    }
}
