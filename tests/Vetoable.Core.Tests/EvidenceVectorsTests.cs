using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0029 §3-4: known answers. <c>Vectors/spec-v0-test-vectors.json</c> is the specification's own file (version 1, unchanged);
/// <c>Vectors/evidence-v2-vectors.json</c> holds the version 2 answers, computed by <c>Vectors/reference-v2.py</c> from the ADR's
/// words. Both are FROZEN: a test that fails here means a format changed, which needs a new version, not a new answer.
/// </summary>
public class EvidenceVectorsTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    private static JsonElement File(string name)
    {
        using var stream = typeof(EvidenceVectorsTests).Assembly.GetManifestResourceStream($"Vetoable.Core.Tests.Vectors.{name}")!;
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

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
        var vectors = File("spec-v0-test-vectors.json").GetProperty("fingerprint").EnumerateArray().ToList();
        Assert.Equal(4, vectors.Count);
        foreach (var v in vectors)
        {
            var expected = v.GetProperty("sha256").GetString()!;
            Assert.Equal(expected, DiffFingerprint.Compute(DiffOf(v), 1));
            Assert.Equal(1, DiffFingerprint.VersionOf(expected));
            Assert.True(DiffFingerprint.Matches(DiffOf(v), expected)); // a stored version 1 fingerprint is still compared by its own rule
            Assert.NotEqual(expected, DiffFingerprint.Compute(DiffOf(v)));
        }
    }

    [Fact]
    public void Version_2_fingerprints_canonical_texts_and_record_digests_are_the_known_answers()
    {
        var vectors = File("evidence-v2-vectors.json").GetProperty("fingerprint").EnumerateArray().ToList();
        Assert.Equal(6, vectors.Count); // the specification's four diffs, one for what only version 2 pins, one with declarations (section d)
        foreach (var v in vectors)
        {
            var diff = DiffOf(v);
            Assert.Equal(v.GetProperty("canonical").GetString(), DiffFingerprint.Canonical(diff));
            Assert.Equal(v.GetProperty("fingerprint").GetString(), DiffFingerprint.Compute(diff));
            Assert.Equal(v.GetProperty("fingerprint").GetString(), DiffFingerprint.Compute(diff, 2));
            Assert.Equal(v.GetProperty("recordCanonical").GetString(), DiffFingerprint.RecordCanonical(diff));
            Assert.Equal(v.GetProperty("record").GetString(), DiffFingerprint.RecordOf(diff));
            Assert.Equal(2, DiffFingerprint.VersionOf(DiffFingerprint.Compute(diff)));
            Assert.True(DiffFingerprint.Matches(diff, v.GetProperty("fingerprint").GetString()));
        }
        // Section d (ADR 0028 §8, ADR 0029 §3): after x, ordered, and before r in the record digest; absent from every vector without declarations.
        Assert.Equal("v2:9fdb0231793f95ba8c302a8a091704bcc7c181f4ae3f671ffdb7121a0f68f01d", vectors[5].GetProperty("fingerprint").GetString());
        Assert.EndsWith(",\"x\":[],\"d\":[\"Ledger.CreatedAt:time\",\"Ledger.LastModified:time\",\"Ledger.LastModifiedBy:person\",\"Ledger.Version:token\"]}", vectors[5].GetProperty("canonical").GetString());
        Assert.EndsWith("\"Ledger.Version:token\"],\"r\":[\"t:2027-01-12T09:14:03.4821170+00:00\"]}", vectors[5].GetProperty("recordCanonical").GetString());
        Assert.All(vectors.Take(5), v => Assert.DoesNotContain("\"d\":", v.GetProperty("canonical").GetString()));
        Assert.Equal(4, DiffOf(vectors[5]).Declared.Count);
        // Pinned here too, so that the file and the code cannot drift together unnoticed.
        Assert.Equal("v2:1df5afc2c20d6381a57c9e992adb6379d61149f704f633fd869cd517ac66be76", vectors[0].GetProperty("fingerprint").GetString());
        Assert.Equal("{\"alg\":\"vetoable-diff-2\",\"c\":[{\"e\":\"Café\",\"k\":\"a,b\",\"t\":\"Modified\",\"f\":[[\"Name\",null,\"Zoë\",null],[\"Note\",\"R&D <\\\"x\\\"> it's 5+5\",\"tab\\there 😀\",null]]}],\"x\":[[\"email\",\"d\",\"{}\"],[\"webhook\",\"d\",\"{\\\"a\\\":\\\"b\\\"}\"]]}",
            vectors[2].GetProperty("canonical").GetString()); // non-ASCII, quotes, &, <, >, +, an apostrophe: themselves, except the quote
    }

    [Fact]
    public void Version_2_does_not_normalise_and_never_lets_two_lone_surrogates_hash_alike()
    {
        static Diff With(string value) => new([new EntityChange("E", "1", ChangeKind.Added, [new FieldChange("F", null, value)])], []);
        Assert.NotEqual(DiffFingerprint.Compute(With("é")), DiffFingerprint.Compute(With("e\u0301"))); // é in one code point and in two: different values
        Assert.Equal("\"a\\ud83d|b\"", CanonicalText.String("a\ud83d|b"));
        Assert.Equal("0c86f85732057814d1590e84880cc1917bc76bbb9b7977ea58564483177cf1b8", CanonicalText.Sha256(CanonicalText.String("a\ud83d|b")));
        Assert.Equal("v2:2546f3a5ff66722019ad2277fb9b273a377ad2361c3c53f1bdb8b33c15f3e4be", DiffFingerprint.Compute(With("x\ud83dy")));
        Assert.Equal("v2:1e730447e8b6a788aab20ba255f305d6648bcd2cf38a336d93430aba09e04122", DiffFingerprint.Compute(With("x\ud83cy"))); // version 1 hashed both as U+FFFD
        Assert.Equal("fa7e65c4c2b378bca28411f724fee10266c2ff513fcf9d8381909ee89310e219", DiffFingerprint.Compute(With("x\ud83dy"), 1));
        Assert.Equal("fa7e65c4c2b378bca28411f724fee10266c2ff513fcf9d8381909ee89310e219", DiffFingerprint.Compute(With("x\ud83cy"), 1));
    }

    [Theory]
    [InlineData("\u0000\u001f", "\"\\u0000\\u001f\"")]
    [InlineData("\b\t\n\f\r", "\"\\b\\t\\n\\f\\r\"")]
    [InlineData("\"\\/", "\"\\\"\\\\/\"")]
    [InlineData("<>&'+`\u007f\u2028é😀", "\"<>&'+`\u007f\u2028é😀\"")]
    public void A_canonical_string_has_exactly_the_escapes_of_the_ADR(string value, string written) => Assert.Equal(written, CanonicalText.String(value));

    [Fact]
    public void Canonical_numbers_times_and_objects_are_written_one_way()
    {
        Assert.Equal("null", CanonicalText.String(null));
        Assert.Equal(["0", "7", "-3", "1000000"], new long[] { 0, 7, -3, 1_000_000 }.Select(CanonicalText.Number));
        Assert.Equal("2027-01-12T09:14:03.482117Z", CanonicalText.Time(new DateTimeOffset(2027, 1, 12, 11, 14, 3, TimeSpan.FromHours(2)).AddTicks(4821179)));
        Assert.Equal("2027-01-12T09:14:03.000000Z", CanonicalText.Time(new DateTimeOffset(2027, 1, 12, 9, 14, 3, TimeSpan.Zero)));
        Assert.Equal("{\"b\":1,\"a\":[true,false]}", CanonicalText.Object(("b", "1"), ("a", CanonicalText.Array([CanonicalText.Bool(true), CanonicalText.Bool(false)])))); // the order given, never sorted
    }

    [Theory]
    [InlineData("5c6dfd558461369a0323a6d9d0bf77d9efc48885d743f669122605b43c8e45ff", 1)]
    [InlineData("v2:5c6dfd558461369a0323a6d9d0bf77d9efc48885d743f669122605b43c8e45ff", 2)]
    [InlineData("v3:5c6dfd558461369a0323a6d9d0bf77d9efc48885d743f669122605b43c8e45ff", 0)]
    [InlineData("5C6DFD558461369A0323A6D9D0BF77D9EFC48885D743F669122605B43C8E45FF", 0)]
    [InlineData("v2:5c6d", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void A_fingerprint_states_its_version_and_an_unknown_one_matches_nothing(string? fingerprint, int version)
    {
        Assert.Equal(version, DiffFingerprint.VersionOf(fingerprint));
        if (version == 0) Assert.False(DiffFingerprint.Matches(Diff.Empty, fingerprint));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiffFingerprint.Compute(Diff.Empty, 3));
    }

    [Fact]
    public void Version_1_audit_hashes_are_the_specifications_answers_and_the_chain_verifies_by_the_old_rule()
    {
        var vectors = File("spec-v0-test-vectors.json").GetProperty("auditChain").EnumerateArray().ToList();
        Assert.Equal(3, vectors.Count);
        var chain = new List<AuditEntry>();
        foreach (var v in vectors)
        {
            var (entry, draft) = EntryOf(v);
            Assert.Equal(v.GetProperty("hashedText").GetString(), AuditChain.HashedText(1, entry.PrevHash, entry.Seq, draft));
            Assert.Equal(v.GetProperty("sha256").GetString(), AuditChain.Hash(1, entry.PrevHash, entry.Seq, draft));
            Assert.Equal(1, entry.HashVersion); // an entry that says no version is version 1
            chain.Add(entry);
        }
        Assert.Null(AuditChain.FindBreak(chain));
    }

    [Fact]
    public void Version_2_audit_hashes_are_the_known_answers()
    {
        var vectors = File("evidence-v2-vectors.json").GetProperty("auditChain").EnumerateArray().ToList();
        Assert.Equal(4, vectors.Count);
        var chain = new List<AuditEntry>();
        foreach (var v in vectors)
        {
            var (entry, draft) = EntryOf(v);
            Assert.Equal(v.GetProperty("hashedText").GetString(), AuditChain.HashedText(2, entry.PrevHash, entry.Seq, draft));
            Assert.Equal(entry.Hash, AuditChain.Hash(2, entry.PrevHash, entry.Seq, draft));
            Assert.Equal(entry.Hash, AuditChain.Hash(entry.PrevHash, entry.Seq, draft)); // new entries are version 2
            chain.Add(entry);
        }
        Assert.Null(AuditChain.FindBreak(chain));
        Assert.Equal("8c9fe61504c0941af4fe6ebe22acc3648a5032e336665a311bfe3295a232aa6b", chain[^1].Hash);
        Assert.StartsWith("[\"vetoable-audit-2\",\"0000000000000000000000000000000000000000000000000000000000000000\",\"1\",\"5f0c2b1e-8a43-4c7e-9d10-3b6f2a7c4e01\",\"Proposed\",\"priya via agent:assistant\",\"2027-01-12T09:14:03.482117Z\",\"{\\\"actionName\\\":",
            vectors[0].GetProperty("hashedText").GetString());
    }
}
