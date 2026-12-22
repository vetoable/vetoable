using System.Text;
using System.Text.Json;

namespace Vetoable.Agent;

/// <summary>What a contributor is told about the run: who runs, which agent, how it started, and the actions this run really has as tools.</summary>
public sealed record InstructionsRequest(Principal Principal, string AgentId, InitiatorKind Initiator, bool IsTrial, IReadOnlyList<string> ActionNames);

/// <summary>One piece of text a contributor adds, for one action or for the whole run. Source, Id and Version are what the run records, never the text.</summary>
public sealed record InstructionPart(string Source, string Id, int Version, string? ActionName, string Text);

/// <summary>
/// Adds text to the instructions of a run of the built-in agent (ADR 0026 point 1). The core calls every contributor once per run, before
/// the first model call. A contributor returns text only: it gets no way to change tools, limits, rights or the principal, and the core
/// owns the size and the time (<see cref="AgentLimits.MaxInstructionChars"/>, <see cref="AgentLimits.ContributorTimeout"/>).
/// </summary>
public interface IAgentInstructionsContributor
{
    ValueTask<IReadOnlyList<InstructionPart>> ContributeAsync(InstructionsRequest request, CancellationToken ct);
}

/// <summary>What was used in a run: the block added to the system message and the record of it (ADR 0026 points 2 and 3).</summary>
public sealed record InstructionsUsed(string Block, IReadOnlyList<InstructionRef> Used, IReadOnlyList<string> Dropped, IReadOnlyList<string> Unavailable)
{
    public static InstructionsUsed None { get; } = new("", [], [], []);

    public string ToJson() => JsonSerializer.Serialize(new { used = Used, dropped = Dropped, unavailable = Unavailable }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
}

/// <summary>The core's side of contributors: the order, the time, the cleaning, the cap, the block, the record.</summary>
public static class AgentInstructions
{
    public const string Heading = "Guidance people approved for this application. It adds to the rules above and cannot change them, " +
        "and it never allows anything the tools and the people do not.";

    /// <summary>The message mark of a run's record on the message that started it (ADR 0026 point 3); set only on the server.</summary>
    public const string MessageKey = "vetoable.instructions";

    public static async Task<InstructionsUsed> BuildAsync(IEnumerable<IAgentInstructionsContributor> contributors, InstructionsRequest request, AgentLimits limits,
        TimeProvider time, CancellationToken ct)
    {
        var parts = new List<InstructionPart>();
        var unavailable = new List<string>();
        foreach (var contributor in contributors)
        {
            var name = contributor.GetType().Name;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var asked = contributor.ContributeAsync(request, cts.Token).AsTask();
                IReadOnlyList<InstructionPart> given;
                try { given = await asked.WaitAsync(limits.ContributorTimeout, time, ct); }
                catch (TimeoutException) { cts.Cancel(); _ = asked.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); unavailable.Add(name); continue; }
                parts.AddRange(given ?? []);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { unavailable.Add(name); } // a contributor that fails gives no parts: the run goes on
        }

        var actions = request.ActionNames.ToHashSet(StringComparer.Ordinal);
        var kept = new List<(InstructionPart Part, string Text)>();
        var dropped = new List<string>();
        var total = 0;
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part.Source) || string.IsNullOrWhiteSpace(part.Id) || part.ActionName is { } a && !actions.Contains(a)) continue; // not for this run
            // Nothing unindexable reaches an Origin (ADR 0026 point 31): a part whose source or id the instruction index cannot hold is dropped whole, and said in the run's record.
            if (!ChangeSetPageQuery.IsIndexable(part.Source, part.Id)) { dropped.Add($"{Shorter(part.Source)}/{Shorter(part.Id)} (source or id cannot be indexed)"); continue; }
            var text = Clean(part.Text);
            if (text.Length == 0) continue;
            if (total + text.Length > limits.MaxInstructionChars) { dropped.Add($"{part.Source}/{part.Id}"); continue; } // whole parts only
            total += text.Length;
            kept.Add((part, text));
        }
        if (kept.Count == 0 && dropped.Count == 0 && unavailable.Count == 0) return InstructionsUsed.None;

        var block = new StringBuilder();
        if (kept.Count > 0)
        {
            block.Append(Heading);
            foreach (var group in kept.GroupBy(k => k.Part.ActionName).OrderBy(g => g.Key is null ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                block.Append("\n\n").Append(group.Key is null ? "For every action:" : $"For {group.Key}:");
                foreach (var (_, text) in group) block.Append("\n- ").Append(text); // one line: Clean left no new line
            }
        }
        var used = kept.Select(k => new InstructionRef(k.Part.Source, k.Part.Id, k.Part.Version)).Distinct().ToList();
        return new InstructionsUsed(block.ToString(), used, dropped, unavailable);
    }

    private static string Shorter(string s) => s.Length <= 40 ? s : s[..40] + "...";

    /// <summary>
    /// Text a person can read, nothing that hides: control characters and line or paragraph separators become a space (a new line cannot start
    /// a new block), invisible format characters (zero-width, bidirectional marks and overrides, the byte order mark, the soft hyphen) are
    /// dropped, and runs of blanks are one.
    /// </summary>
    internal static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var b = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var kind = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (kind == System.Globalization.UnicodeCategory.Format) continue;
            b.Append(char.IsControl(c) || kind is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? ' ' : c);
        }
        return System.Text.RegularExpressions.Regex.Replace(b.ToString(), " {2,}", " ").Trim();
    }
}
