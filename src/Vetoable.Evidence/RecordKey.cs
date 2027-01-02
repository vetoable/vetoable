using System.Text;

namespace Vetoable;

/// <summary>
/// A row's key as diffs, the record index and the API show it (review E2-1). One part is the value as it is ("1048"); a
/// composite key joins its parts with "," and escapes "\" and "," inside a part ("bob,admin"; ("a,b", "c") is "a\,b,c" and
/// ("a", "b,c") is "a,b\,c"), so a key always reads back as the parts it was made of.
/// </summary>
public static class RecordKey
{
    public static string Join(IReadOnlyList<string?> parts) =>
        parts.Count == 1 ? parts[0] ?? "" : string.Join(",", parts.Select(p => (p ?? "").Replace("\\", "\\\\").Replace(",", "\\,")));

    /// <summary>The parts of a key of <paramref name="count"/> parts; a malformed one (another count, a lone "\") is a FormatException.</summary>
    public static IReadOnlyList<string> Split(string key, int count)
    {
        if (count == 1) return [key];
        var parts = new List<string>();
        var part = new StringBuilder();
        for (var i = 0; i < key.Length; i++)
        {
            var c = key[i];
            if (c == '\\')
            {
                if (i + 1 >= key.Length || key[i + 1] is not ('\\' or ',')) throw new FormatException("A key has a \\ that escapes nothing.");
                part.Append(key[++i]);
            }
            else if (c == ',') { parts.Add(part.ToString()); part.Clear(); }
            else part.Append(c);
        }
        parts.Add(part.ToString());
        return parts.Count == count ? parts : throw new FormatException($"The key has {parts.Count} parts, not {count}.");
    }
}
