using System.Security.Cryptography;
using System.Text;

namespace Vetoable.Core.Tests;

/// <summary>ADR 0028 §8, ADR 0029 §3: the stamped declarations of the entities in a diff are a section of the fingerprint's text, and only when there are any.</summary>
public class DeclaredFingerprintTests
{
    private static Diff Diff(params string[] declared) =>
        new([new EntityChange("Ledger", "1", ChangeKind.Modified, [new FieldChange("Title", "a", "b")])], []) { Declared = declared };

    [Fact]
    public void Without_a_declaration_the_text_is_what_it_was_before_the_section_existed() =>
        Assert.Equal("{\"alg\":\"vetoable-diff-2\",\"c\":[{\"e\":\"Ledger\",\"k\":\"1\",\"t\":\"Modified\",\"f\":[[\"Title\",\"a\",\"b\",null]]}],\"x\":[]}", DiffFingerprint.Canonical(Diff()));

    [Fact]
    public void A_declaration_is_a_last_section_in_canonical_order_and_its_hash_is_the_text_hashed()
    {
        var text = DiffFingerprint.Canonical(Diff("Ledger.LastModified:Time", "Ledger.ExpiresAt:Time"));
        Assert.EndsWith(",\"x\":[],\"d\":[\"Ledger.ExpiresAt:Time\",\"Ledger.LastModified:Time\"]}", text);
        Assert.Equal("v2:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), DiffFingerprint.Compute(Diff("Ledger.ExpiresAt:Time", "Ledger.LastModified:Time")));
    }

    [Fact]
    public void Any_change_of_the_declarations_changes_the_fingerprint_and_the_order_does_not()
    {
        var one = DiffFingerprint.Compute(Diff("Ledger.LastModified:Time"));
        Assert.NotEqual(DiffFingerprint.Compute(Diff()), one);
        Assert.NotEqual(one, DiffFingerprint.Compute(Diff("Ledger.LastModified:Person")));
        Assert.Equal(DiffFingerprint.Compute(Diff("a.b:Time", "c.d:Token")), DiffFingerprint.Compute(Diff("c.d:Token", "a.b:Time")));
        Assert.True(DiffFingerprint.Matches(Diff("Ledger.LastModified:Time"), one));
        Assert.Equal(DiffFingerprint.Compute(Diff(), 1), DiffFingerprint.Compute(Diff("Ledger.LastModified:Time"), 1)); // version 1 never knew them
    }

    [Fact]
    public void The_stale_reason_names_the_entity_whose_declaration_moved()
    {
        var moved = StatusReasons.FirstDifference(Diff("Ledger.LastModified:Time"), Diff());
        Assert.Equal(("declaration", "Ledger"), (moved!.Kind, moved.Entity));
        Assert.Null(StatusReasons.FirstDifference(Diff("Ledger.LastModified:Time"), Diff("Ledger.LastModified:Time")));
    }
}
