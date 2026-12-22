using System.Security.Cryptography;
using System.Text;

namespace Vetoable;

/// <summary>
/// The hash chain of the append-only audit (tamper evidence), per ChangeSet. Versioned (ADR 0029 §1, §4): version 1 joined its fields
/// with an unescaped <c>|</c>; version 2 hashes a canonical array, so no field can run into the next. New entries are version 2;
/// an entry is always checked by the rule of the version it states.
/// </summary>
public static class AuditChain
{
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The version new entries are written in: what a store puts in <see cref="AuditEntry.HashVersion"/>.</summary>
    public const int Current = 2;

    private const string Algorithm2 = "vetoable-audit-2";

    /// <summary>The hash of a new entry, in the current version.</summary>
    public static string Hash(string prevHash, long seq, AuditDraft d) => Hash(Current, prevHash, seq, d);

    public static string Hash(int version, string prevHash, long seq, AuditDraft d) => version switch
    {
        1 => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(HashedText(1, prevHash, seq, d)))),
        2 => CanonicalText.Sha256(HashedText(2, prevHash, seq, d)),
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "This library knows audit hash versions 1 and 2."),
    };

    /// <summary>The text the hash is taken from: for tests and for a reader who checks an entry by hand.</summary>
    public static string HashedText(int version, string prevHash, long seq, AuditDraft d) => version switch
    {
        1 => FormattableString.Invariant($"{prevHash}|{seq}|{d.ChangeSetId}|{d.Event}|{d.ActorId}|{d.AtUtc.UtcDateTime:O}|{d.PayloadJson}"),
        2 => CanonicalText.Array(new[]
        {
            Algorithm2, prevHash, CanonicalText.Number(seq), d.ChangeSetId.ToString("D"), d.Event, d.ActorId, CanonicalText.Time(d.AtUtc), d.PayloadJson,
        }.Select(CanonicalText.String)),
        _ => throw new ArgumentOutOfRangeException(nameof(version)),
    };

    public static bool Knows(int version) => version is 1 or 2;

    /// <summary>
    /// Why this entry does not follow <paramref name="prev"/> (the previous hash of its chain) after an entry of <paramref name="prevVersion"/>
    /// (0: none), as an <see cref="AuditProblem"/> code; null when it does.
    /// </summary>
    public static string? Check(AuditEntry e, string prev, int prevVersion)
    {
        if (!Knows(e.HashVersion)) return AuditProblem.UnknownVersion;
        if (e.HashVersion < prevVersion) return AuditProblem.VersionWentBack; // the weaker rule is never accepted for a newer entry
        return e.PrevHash == prev && e.Hash == Hash(e.HashVersion, prev, e.Seq, new AuditDraft(e.ChangeSetId, e.Event, e.ActorId, e.AtUtc, e.PayloadJson))
            ? null : AuditProblem.EntryChanged;
    }

    /// <summary>
    /// Returns the first broken Seq, or null if intact. The chain is per ChangeSet: each entry links to the previous
    /// entry of the same ChangeSet (only the CAS winner appends, so there is no contention between ChangeSets).
    /// </summary>
    public static long? FindBreak(IReadOnlyList<AuditEntry> entries)
    {
        long? first = null;
        foreach (var group in entries.GroupBy(e => e.ChangeSetId))
        {
            var (prev, version) = (Genesis, 0);
            foreach (var e in group.OrderBy(e => e.Seq))
            {
                if (Check(e, prev, version) is not null) { first = first is { } f ? Math.Min(f, e.Seq) : e.Seq; break; }
                (prev, version) = (e.Hash, e.HashVersion);
            }
        }
        return first;
    }

    /// <summary>
    /// The chain of one ChangeSet alone: intact AND complete, one entry per version (R5 + R7), so deleting the last entries is
    /// detected (B31). The first problem in words, or null. It does not look at the ChangeSet's content: whether the stored
    /// suggestion is the one the chain describes is <see cref="AuditVerifier.Verify"/> (ADR 0029 §9).
    /// </summary>
    public static string? Verify(ChangeSet cs, IReadOnlyList<AuditEntry> entries)
    {
        var own = entries.Where(e => e.ChangeSetId == cs.Id).ToList();
        if (FindBreak(own) is { } seq) return $"Audit entry {seq} of {cs.Id} was changed.";
        var transitions = own.Count(e => !AuditEvents.MovesNoVersion(e.Event));
        return transitions != cs.Version ? $"{cs.Id} is at version {cs.Version} but has {transitions} audit entries." : null;
    }
}
