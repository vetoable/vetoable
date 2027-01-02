using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034: the netstandard2.0 build gives the known answers the net10.0 core gives. The vectors are ADR 0029's frozen files (the
/// ones Vetoable.Core.Tests checks against the net10.0 build); the four diffs at the end are an EF6 spike's, whose fingerprints were
/// printed on .NET 10 and on .NET Framework 4.8 (December 2026).
/// </summary>
public class GoldenValuesTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    private static JsonElement Vectors(string name) => JsonDocument.Parse(BuildUnderTest.Resource($"Vectors.{name}")).RootElement.Clone();

    private static Diff DiffOf(JsonElement vector) => vector.GetProperty("diff").Deserialize<Diff>(Json)!;

    private static (AuditEntry Entry, AuditDraft Draft) EntryOf(JsonElement vector)
    {
        var e = vector.GetProperty("entry");
        var draft = new AuditDraft(e.GetProperty("changeSetId").GetGuid(), e.GetProperty("event").GetString()!, e.GetProperty("actor").GetString()!,
            e.GetProperty("atUtc").GetDateTimeOffset(), e.GetProperty("payloadJson").GetString()!);
        var entry = new AuditEntry(e.GetProperty("seq").GetInt64(), draft.ChangeSetId, draft.Event, draft.ActorId, draft.AtUtc, draft.PayloadJson,
            e.GetProperty("prevHash").GetString()!, e.GetProperty("hash").GetString()!) { HashVersion = e.TryGetProperty("hashVersion", out var v) ? v.GetInt32() : 1 };
        return (entry, draft);
    }

    [Fact]
    public void Version_1_fingerprints_are_the_specifications_answers()
    {
        var vectors = Vectors("spec-v0-test-vectors.json").GetProperty("fingerprint").EnumerateArray().ToList();
        Assert.Equal(4, vectors.Count);
        foreach (var v in vectors) Assert.Equal(v.GetProperty("sha256").GetString(), DiffFingerprint.Compute(DiffOf(v), 1));
    }

    [Fact]
    public void Version_2_fingerprints_canonical_texts_and_record_digests_are_the_known_answers()
    {
        var vectors = Vectors("evidence-v2-vectors.json").GetProperty("fingerprint").EnumerateArray().ToList();
        Assert.Equal(6, vectors.Count);
        foreach (var v in vectors)
        {
            var diff = DiffOf(v);
            Assert.Equal(v.GetProperty("canonical").GetString(), DiffFingerprint.Canonical(diff));
            Assert.Equal(v.GetProperty("fingerprint").GetString(), DiffFingerprint.Compute(diff));
            Assert.Equal(v.GetProperty("recordCanonical").GetString(), DiffFingerprint.RecordCanonical(diff));
            Assert.Equal(v.GetProperty("record").GetString(), DiffFingerprint.RecordOf(diff));
            Assert.True(DiffFingerprint.Matches(diff, v.GetProperty("fingerprint").GetString()));
        }
    }

    [Fact]
    public void Lone_surrogates_and_unnormalised_text_hash_as_on_net10()
    {
        static Diff With(string value) => new([new EntityChange("E", "1", ChangeKind.Added, [new FieldChange("F", null, value)])], []);
        Assert.Equal("v2:2546f3a5ff66722019ad2277fb9b273a377ad2361c3c53f1bdb8b33c15f3e4be", DiffFingerprint.Compute(With("x\ud83dy")));
        Assert.Equal("v2:1e730447e8b6a788aab20ba255f305d6648bcd2cf38a336d93430aba09e04122", DiffFingerprint.Compute(With("x\ud83cy")));
        // Version 1 hashed both as U+FFFD: one frozen answer for the two (the one the net10.0 build gives, Vetoable.Core.Tests has it too).
        Assert.Equal("fa7e65c4c2b378bca28411f724fee10266c2ff513fcf9d8381909ee89310e219", DiffFingerprint.Compute(With("x\ud83dy"), 1));
        Assert.Equal("fa7e65c4c2b378bca28411f724fee10266c2ff513fcf9d8381909ee89310e219", DiffFingerprint.Compute(With("x\ud83cy"), 1));
        Assert.NotEqual(DiffFingerprint.Compute(With("é")), DiffFingerprint.Compute(With("e\u0301")));
    }

    [Fact]
    public void Version_1_and_2_audit_hashes_are_the_known_answers_and_the_chains_verify()
    {
        foreach (var (file, version, count) in new[] { ("spec-v0-test-vectors.json", 1, 3), ("evidence-v2-vectors.json", 2, 4) })
        {
            var vectors = Vectors(file).GetProperty("auditChain").EnumerateArray().ToList();
            Assert.Equal(count, vectors.Count);
            var chain = new List<AuditEntry>();
            foreach (var v in vectors)
            {
                var (entry, draft) = EntryOf(v);
                Assert.Equal(v.GetProperty("hashedText").GetString(), AuditChain.HashedText(version, entry.PrevHash, entry.Seq, draft));
                Assert.Equal(version == 1 ? v.GetProperty("sha256").GetString() : entry.Hash, AuditChain.Hash(version, entry.PrevHash, entry.Seq, draft));
                chain.Add(entry);
            }
            Assert.Null(AuditChain.FindBreak(chain));
        }
    }

    // ---- the EF6 spike: diffs captured from EF6, fingerprinted on .NET 10 and on .NET Framework 4.8 ----

    private static FieldChange F(string field, string? before, string? after) => new(field, before, after);

    /// <summary>RefundOrder(n): the order changes, a refund line is added (independent association), a watcher link is added (many-to-many).</summary>
    private static Diff Refund(int order, string amount) => new(
    [
        new EntityChange("OrderLine", "+1", ChangeKind.Added, [F("Sku", null, "REFUND"), F("Quantity", null, "1"), F("Amount", null, "-" + amount), F("Note", null, "arrived broken"), F("Order", null, $"{order}")]),
        new EntityChange("Order", $"{order}", ChangeKind.Modified, [F("Status", "Paid", "Refunded"), F("RefundedTotal", "0", amount)]),
        new EntityChange("Order_Watchers", $"{order},{order}", ChangeKind.Added, [F("Order_Watchers_Source", null, $"{order}"), F("Order_Watchers_Target", null, $"{order}")]),
    ], []);

    [Fact]
    public void The_spikes_refund_has_the_fingerprint_printed_on_net10_and_on_net48()
    {
        var diff = Refund(1, "86.4");
        // evidence-capture.log: "the canonical text the fingerprint is taken from (core's DiffFingerprint.Canonical, netstandard2.0 build)"
        Assert.Equal("{\"alg\":\"vetoable-diff-2\",\"c\":[{\"e\":\"Order\",\"k\":\"1\",\"t\":\"Modified\",\"f\":[[\"RefundedTotal\",\"0\",\"86.4\",null],[\"Status\",\"Paid\",\"Refunded\",null]]},{\"e\":\"OrderLine\",\"k\":\"+1\",\"t\":\"Added\",\"f\":[[\"Amount\",null,\"-86.4\",null],[\"Note\",null,\"arrived broken\",null],[\"Order\",null,\"1\",null],[\"Quantity\",null,\"1\",null],[\"Sku\",null,\"REFUND\",null]]},{\"e\":\"Order_Watchers\",\"k\":\"1,1\",\"t\":\"Added\",\"f\":[[\"Order_Watchers_Source\",null,\"1\",null],[\"Order_Watchers_Target\",null,\"1\",null]]}],\"x\":[]}",
            DiffFingerprint.Canonical(diff));
        Assert.Equal("v2:1590502057fdee1890ca005e4336aa6cc27e5e8feb3c4ae2558d885a936676a9", DiffFingerprint.Compute(diff)); // printed on .NET 10 and on .NET Framework 4.8
    }

    [Fact]
    public void The_spikes_edmx_refund_has_the_fingerprint_printed_on_net10_and_on_net48() =>
        Assert.Equal("v2:7abc2b216dce8a948b834b62c7e02631ea1defd28a595831aceb9ca014ddedd0", DiffFingerprint.Compute(Refund(3, "12.5")));

    [Fact]
    public void The_spikes_reassign_and_move_have_the_fingerprints_printed_on_net10()
    {
        Assert.Equal("v2:cbbbb0129f6964ace686d53307306af813bf9e47cf41265a4a9092c755a37050",
            DiffFingerprint.Compute(new Diff([new EntityChange("Order", "1", ChangeKind.Modified, [F("CustomerId", "1", "2")])], [])));
        Assert.Equal("v2:e3f916abab254e29dba1c9f3431515522da9baeedb7841d48e1c89e527b3e438", DiffFingerprint.Compute(new Diff(
        [
            new EntityChange("OrderLine", "3", ChangeKind.Modified, [F("Order", "2", "3")]),
            new EntityChange("Order_Watchers", "2,3", ChangeKind.Deleted, [F("Order_Watchers_Source", "2", null), F("Order_Watchers_Target", "3", null)]),
        ], [])));
    }
}
