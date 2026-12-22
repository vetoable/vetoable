using System.Security.Cryptography;
using System.Text.Json;

namespace Vetoable;

/// <summary>
/// The fingerprint of a diff (R3): what "applied == approved" compares. Order-independent, and versioned (ADR 0029 §1, §3): version 1
/// is 64 hex digits from a serializer's default text; version 2 is <c>v2:</c> and 64 hex digits from <see cref="CanonicalText"/>.
/// New fingerprints are version 2; a stored version 1 fingerprint is still compared by the version 1 rule, never rewritten.
/// Covers changes and effects with their payloads; not the names for people or the replay tape (<see cref="RecordOf"/> covers those).
/// </summary>
public static class DiffFingerprint
{
    /// <summary>The version new fingerprints are written in.</summary>
    public const int Current = 2;

    private const string Prefix2 = "v2:", Algorithm2 = "vetoable-diff-2", RecordAlgorithm2 = "vetoable-diff-record-2";

    public static string Compute(Diff diff) => Compute(diff, Current);

    /// <summary>The fingerprint by the rule of <paramref name="version"/>: what a stored fingerprint of that version is compared with.</summary>
    public static string Compute(Diff diff, int version) => version switch
    {
        1 => Version1(diff),
        2 => Prefix2 + CanonicalText.Sha256(Canonical(diff)),
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "This library knows fingerprint versions 1 and 2."),
    };

    /// <summary>The version a fingerprint states: 1 for 64 hex digits, 2 for <c>v2:</c> and 64 hex digits, 0 for anything else.</summary>
    public static int VersionOf(string? fingerprint) => fingerprint switch
    {
        { Length: 64 } f when IsHex(f) => 1,
        { Length: 67 } f when f.StartsWith(Prefix2, StringComparison.Ordinal) && IsHex(f.AsSpan(3)) => 2,
        _ => 0,
    };

    /// <summary>Whether <paramref name="fingerprint"/> is this diff's, by the rule of the version the fingerprint states.</summary>
    public static bool Matches(Diff diff, string? fingerprint) =>
        VersionOf(fingerprint) is var version and not 0 && Compute(diff, version) == fingerprint;

    /// <summary>The version 2 text the hash is taken from (ADR 0029 §3): for tests and for a reader who checks a hash by hand.</summary>
    public static string Canonical(Diff diff) => Text(diff, Algorithm2, record: false);

    /// <summary>
    /// The digest of a diff as it is stored, for evidence (ADR 0029 §3): the fingerprint's text and also each row's name for people
    /// and the replay tape. The audit log records it at Proposed and at Applied, so a verifier sees a stored diff that was edited.
    /// </summary>
    public static string RecordOf(Diff diff) => Prefix2 + CanonicalText.Sha256(RecordCanonical(diff));

    public static string RecordCanonical(Diff diff) => Text(diff, RecordAlgorithm2, record: true);

    private static string Text(Diff diff, string algorithm, bool record)
    {
        var changes = diff.Changes
            .OrderBy(c => c.Entity, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal)
            .Select(c =>
            {
                var fields = CanonicalText.Array(c.Fields.OrderBy(f => f.Field, StringComparer.Ordinal).Select(f => CanonicalText.Array(
                    [CanonicalText.String(f.Field), CanonicalText.String(f.Before), CanonicalText.String(f.After), CanonicalText.String(f.Ref)])));
                var (e, k, t) = (("e", CanonicalText.String(c.Entity)), ("k", CanonicalText.String(c.Key)), ("t", CanonicalText.String(c.Kind.ToString())));
                if (!record) return CanonicalText.Object(e, k, t, ("f", fields));
                // The placeholder mark is part of the record only when the diff carries one, so a record stored before the mark keeps its text.
                var (n, f) = (("n", CanonicalText.String(c.DisplayName)), ("f", fields));
                return c.PlaceholderKey is { } mark ? CanonicalText.Object(e, k, t, n, ("p", CanonicalText.Bool(mark)), f) : CanonicalText.Object(e, k, t, n, f);
            });
        var effects = diff.Effects
            .OrderBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.PayloadJson, StringComparer.Ordinal)
            .Select(e => CanonicalText.Array([CanonicalText.String(e.Kind), CanonicalText.String(e.Description), CanonicalText.String(e.PayloadJson)]));
        var (alg, c, x) = (("alg", CanonicalText.String(algorithm)), ("c", CanonicalText.Array(changes)), ("x", CanonicalText.Array(effects)));
        // The stamped declarations of the entities in the diff (ADR 0028 §8, ADR 0029 §3): a section only when there are any, so a diff of
        // entities that declare nothing has exactly the text it had before.
        var declared = diff.Declared.Count == 0 ? [] : new[] { ("d", CanonicalText.Array(diff.Declared.Order(StringComparer.Ordinal).Select(CanonicalText.String))) };
        var head = new[] { alg, c, x }.Concat(declared);
        return record ? CanonicalText.Object(head.Append(("r", CanonicalText.Array(diff.Replay.Select(CanonicalText.String)))).ToArray()) : CanonicalText.Object(head.ToArray());
    }

    /// <summary>Version 1, exactly as it was: System.Text.Json's default text. Frozen by the known-answer vectors; never used for a new fingerprint.</summary>
    private static string Version1(Diff diff)
    {
        var canonical = new
        {
            c = diff.Changes
                .OrderBy(c => c.Entity, StringComparer.Ordinal).ThenBy(c => c.Key, StringComparer.Ordinal)
                .Select(c => new
                {
                    e = c.Entity, k = c.Key, t = c.Kind.ToString(),
                    f = c.Fields.OrderBy(f => f.Field, StringComparer.Ordinal).Select(f => new[] { f.Field, f.Before, f.After, f.Ref }),
                }),
            x = diff.Effects
                .OrderBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.PayloadJson, StringComparer.Ordinal)
                .Select(e => new[] { e.Kind, e.Description, e.PayloadJson }),
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text) if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }
}
