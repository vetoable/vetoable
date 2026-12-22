using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0028 §8 with ADR 0029 §9: the stamped declarations of a diff's entities are part of what is fingerprinted, the diff of the
/// apply run carries the same list, and the evidence checks hold them: a verify names an edited list, and apply refuses it.
/// </summary>
public class DeclaredEvidenceTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");

    [Fact]
    public async Task The_applied_diff_carries_the_same_declarations_and_the_chain_and_the_suggestion_agree()
    {
        await using var shop = new Shop(autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("ledgers.open", new { id = 7, title = "Rent" }), Jordan, InitiatorKind.Human);
        Assert.NotEmpty(cs.Diff.Declared);
        Assert.All(cs.Diff.Declared, d => Assert.StartsWith("Ledger.", d));
        Assert.Contains("\"d\":[", DiffFingerprint.Canonical(cs.Diff));
        Assert.True(DiffFingerprint.Matches(cs.Diff, cs.Fingerprint));
        Assert.False(DiffFingerprint.Matches(cs.Diff with { Declared = [] }, cs.Fingerprint)); // the list is in the fingerprint

        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var applied = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.Equal(cs.Diff.Declared, applied.AppliedDiff!.Declared); // the apply run's diff: the same declarations
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var stored = (await store.GetAsync(cs.Id, default))!;
        Assert.Equal(cs.Diff.Declared, stored.Diff.Declared); // kept through the store
        Assert.Equal(cs.Diff.Declared, stored.AppliedDiff!.Declared);
        var chain = await store.GetAuditAsync(cs.Id, default);
        Assert.Equal(DiffFingerprint.RecordOf(stored.AppliedDiff), AuditPayload.Text(chain[^1].PayloadJson, "appliedRecord"));
        Assert.True((await AuditVerifier.VerifyAsync(store, stored, default)).Intact);
    }

    [Theory]
    [InlineData("Diff", AuditElement.Diff)]
    [InlineData("AppliedDiff", AuditElement.AppliedDiff)]
    public async Task A_verify_names_an_edited_list_of_declarations(string which, string element)
    {
        await using var shop = new Shop(autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("ledgers.open", new { id = 7, title = "Rent" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        shop.Query(db =>
        {
            var row = db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id);
            var json = JsonNode.Parse(row.Json)!;
            json[which]!["Declared"]!.AsArray().RemoveAt(0); // one declaration less: as if that field had never been stamped
            row.Json = json.ToJsonString();
            return db.SaveChanges();
        });
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var verify = await AuditVerifier.VerifyAsync(store, (await store.GetAsync(cs.Id, default))!, default);
        Assert.Equal([(AuditProblem.SuggestionChanged, element)], verify.Problems.Select(p => (p.Code, p.Element!)));
    }

    [Fact]
    public async Task Apply_refuses_a_suggestion_whose_declarations_were_edited_after_approval()
    {
        await using var shop = new Shop(autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("ledgers.open", new { id = 7, title = "Rent" }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Query(db =>
        {
            var row = db.Set<ChangeSetRow>().Single(r => r.Id == cs.Id);
            var json = JsonNode.Parse(row.Json)!;
            json["Diff"]!["Declared"] = new JsonArray();
            row.Json = json.ToJsonString();
            return db.SaveChanges();
        });
        var failed = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal((ChangeSetStatus.Failed, StatusReasons.NotWhatTheLogSays([AuditElement.Diff])), (failed.Status, failed.StatusReason));
        Assert.Equal(0, shop.Query(db => db.Set<Ledger>().Count()));
    }
}
