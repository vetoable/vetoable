using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vetoable.AspNetCore;

/// <summary>
/// The safety net under the explain mode's words (ADR 0023, rehearsal 2): an answer is for a business user, so an internal
/// identifier the model echoes from its data - a tool name, an effect key, a wire field of the card, a class or field name -
/// is replaced by what the card shows (the effect's text, the action's label, the entity's and field's labels), or taken
/// out when there is nothing to show. The instructions ask for the same; this holds when the model does not listen.
/// </summary>
internal sealed partial class AnswerWords
{
    /// <summary>Identifier → the words people read; "" = take it out (and a parenthesis around it with it).</summary>
    private readonly Dictionary<string, string> _words = new(StringComparer.Ordinal);

    /// <summary>Identifiers whose parenthesis goes whole: "(hasChangesYouCannotSee is false)" says nothing a person needs.</summary>
    private readonly HashSet<string> _plumbing = new(StringComparer.Ordinal);

    /// <summary>The records the card names (rehearsal 3): their name, key and entity label, to say them by name alone.</summary>
    private readonly List<(string Name, string Key, string? Label)> _records = [];

    /// <summary>The card's wire fields with more than one word (hasChangesYouCannotSee): one word ("status") is plain English.</summary>
    internal static readonly IReadOnlyList<string> WireFields = WireFieldsOf(
        typeof(PersonChangeSet), typeof(PersonEntityChange), typeof(PersonFieldChange), typeof(PersonEffect), typeof(DecisionView), typeof(AgentWork),
        typeof(ServerText), typeof(SamePendingRef), typeof(QuestionTurn), typeof(QuestionAnswer), typeof(QuestionFact))
        .Concat(["howTheAssistantGotHere", "requiredApprovals", "hasChangesYouCannotSee", "statusAtAsk"]).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// The card's yes/no wire fields, said as the fact they state: "(hasChangesYouCannotSee is true)" is "(some changes are
    /// hidden from you)", never nothing - taking it out would change what the answer says.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string True, string False)> YesNo = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["hasChangesYouCannotSee"] = ("some changes are hidden from you", "nothing is hidden from you"),
        ["canApprove"] = ("you can approve it", "you cannot approve it"),
        ["canWithdraw"] = ("you can withdraw it", "you cannot withdraw it"),
        ["canApply"] = ("it can be applied now", "it cannot be applied now"),
        ["canRevert"] = ("you may take it back", "you may not take it back"),
        ["canTakeBack"] = ("it can be taken back", "it cannot be taken back"),
        ["outOfDate"] = ("the data has changed since it was suggested", "the data has not changed since it was suggested"),
        ["appliesOnApprove"] = ("approving applies it at once", "approving does not apply it yet"),
        ["canAsk"] = ("you can ask about it", "you cannot ask about it"),
    };

    /// <summary>The read tools: words for the model, not for people. "query" and "get" are plain English and stay.</summary>
    internal static readonly IReadOnlyList<string> ReadTools = ["describe_model", "describe_entity"];

    public static AnswerWords For(PersonChangeSet shown, PersonCard.Sources s, IEnumerable<string> stepTools)
    {
        var w = new AnswerWords();
        // A wire field has no label: inside a parenthesis it goes with it, in a sentence it reads as words ("required approvals").
        foreach (var f in WireFields) { w.Add(f, Derived(f).ToLowerInvariant()); w._plumbing.Add(f); }
        foreach (var t in ReadTools) w.Add(t, "");
        // Entities and fields: the card's labels ("Catalog item", "Available stock"); class names never reach a person.
        foreach (var e in s.Model?.Entities ?? [])
        {
            w.Add(e.Name, PersonCard.EntityLabel(e.Name));
            foreach (var f in e.Fields) w.Add(f.Name, PersonCard.Label(f.Name));
        }
        foreach (var c in shown.Changes)
        {
            if (c.DisplayName is { Length: > 0 } name && name != "***") w._records.Add((name, c.Key, c.EntityLabel));
            w.Add(c.Entity, c.EntityLabel);
            foreach (var f in c.Fields) w.Add(f.Field, f.Label);
        }
        // Actions, by their name and their tool name: the action's label ("Restock").
        var actions = (s.Model?.Actions.Select(a => a.Name) ?? []).Concat(s.Registry?.Actions.Select(a => a.Name) ?? []).Append(shown.Action).Distinct(StringComparer.Ordinal);
        foreach (var a in actions)
        {
            var label = PersonCard.ActionLabel(a, s);
            w.Add(a, label);
            w.Add(Vetoable.Mcp.VetoableToolset.ToolName(a), label);
        }
        foreach (var t in stepTools) w.Add(t, Derived(t));
        // Effects: what the card says the effect does, else a name made from its key ("eshop.publish-events" → "Publish events").
        foreach (var e in shown.Effects.Where(e => e.Kind != "trigger"))
            w.Add(e.Kind, e.Text is { Length: > 0 } text && text != e.Kind && !text.StartsWith('(') ? text : EffectName(e.Kind));
        return w;
    }

    /// <summary>Words given as they are (identifier → words; "" takes it out): the first wins.</summary>
    public static AnswerWords Of(IEnumerable<KeyValuePair<string, string>> words)
    {
        var w = new AnswerWords();
        foreach (var (id, text) in words) w.Add(id, text);
        return w;
    }

    /// <summary>"eshop.publish-events" → "Publish events", "refresh_embedding" → "Refresh embedding": the key's last part, in words.</summary>
    public static string EffectName(string kind)
    {
        var last = kind[(kind.LastIndexOfAny(['.', ':', '/']) + 1)..];
        return Derived(last.Length > 0 ? last : kind);
    }

    /// <summary>A name made of an identifier: its words, the first capitalised ("stock_add" → "Stock add").</summary>
    public static string Derived(string id)
    {
        var words = CamelWords().Replace(id.Replace('_', ' ').Replace('-', ' ').Replace('.', ' '), "$1 $2").Trim().ToLowerInvariant();
        words = Spaces().Replace(words, " ");
        return words.Length == 0 ? id : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private void Add(string id, string? words)
    {
        if (string.IsNullOrEmpty(id) || !LooksInternal(id) || _words.ContainsKey(id) || id == words) return;
        _words[id] = words ?? "";
    }

    /// <summary>An identifier, not a word: two humps (CatalogItem, hasChangesYouCannotSee) or a _ . - inside (stock_add, eshop.publish-events).</summary>
    internal static bool LooksInternal(string id) =>
        id.Length > 2 && (InnerHump().IsMatch(id) || id.Trim('_', '.', '-').IndexOfAny(['_', '.', '-']) > 0);

    public IReadOnlyCollection<string> Known => _words.Keys;

    /// <summary>The answer with every known identifier in people's words, or taken out.</summary>
    public string Scrub(string text)
    {
        text = ByName(text);
        if (_words.Count == 0) return text;
        var ids = _words.Keys.OrderByDescending(k => k.Length).ToList();
        var any = new Regex(@"(?<![\w.\-])(?:" + string.Join("|", ids.Select(Regex.Escape)) + @")(?![\w\-]|\.\w)", RegexOptions.CultureInvariant);
        if (!any.IsMatch(text)) return text;
        // A yes/no field with its value is the fact it states, wherever it stands.
        var yesNo = YesNo.Keys.Where(_words.ContainsKey).ToList();
        if (yesNo.Count > 0)
            text = new Regex(@"[""'`“‘]?(?<![\w.\-])(?<id>" + string.Join("|", yesNo.Select(Regex.Escape)) + @")[""'`”’]?\s*(?:is|was|=|==|:)?\s*[""'`]?(?<v>true|false)\b[""'`]?",
                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)
                .Replace(text, m => YesNo[m.Groups["id"].Value] is var (yes, no) && m.Groups["v"].Value.Equals("true", StringComparison.OrdinalIgnoreCase) ? yes : no);
        // A parenthesis around plumbing goes whole only when it carries nothing that could be a fact: no number, no yes/no.
        // "(describe_model: stock 100, max 200)" keeps its numbers; only the identifier goes.
        var dropped = ids.Where(k => _words[k].Length == 0 || _plumbing.Contains(k)).ToList();
        if (dropped.Count > 0)
            text = new Regex(@"\s*\([^()]*?(?<![\w.\-])(?:" + string.Join("|", dropped.Select(Regex.Escape)) + @")(?![\w\-]|\.\w)[^()]*\)", RegexOptions.CultureInvariant)
                .Replace(text, m => Factless().IsMatch(m.Value) ? "" : m.Value);
        // Quoted ("eshop.publish-events", `stock_add`) or bare: the quotes go with it.
        var quoted = new Regex(@"[""'`“‘]?(?<![\w.\-])(?<id>" + string.Join("|", ids.Select(Regex.Escape)) + @")(?![\w\-]|\.\w)[""'`”’]?", RegexOptions.CultureInvariant);
        text = quoted.Replace(text, m =>
        {
            var words = _words[m.Groups["id"].Value];
            if (words.Length == 0) return "";
            var atStart = m.Index == 0 || SentenceEnd().IsMatch(text[..m.Index]);
            // Mid-sentence, a sentence-like text starts lower case ("… are tell the other services …" reads "…: tell …" better, but stays short).
            return !atStart && words.Length > 1 && char.IsUpper(words[0]) && char.IsLower(words[1]) && words.Contains(' ')
                ? char.ToLowerInvariant(words[0]) + words[1..]
                : words;
        });
        text = Spaces().Replace(text, " ");
        text = SpaceBeforePunct().Replace(text, "$1");
        text = EmptyParens().Replace(text, "");
        text = ParenLead().Replace(text, "(");
        text = ParenTail().Replace(text, ")");
        return text.Trim();
    }

    /// <summary>Records the card names, given by their name and the records (name, key, entity label).</summary>
    public static AnswerWords Of(IEnumerable<KeyValuePair<string, string>> words, IEnumerable<(string Name, string Key, string? Label)> records)
    {
        var w = Of(words);
        w._records.AddRange(records);
        return w;
    }

    /// <summary>
    /// A record by its name alone (rehearsal 3: 'the Catalog item "Adventurer GPS Watch" (key 99)'): in a sentence that says the
    /// name, its key in parentheses goes, and so do the entity's label and the quotes right around the name. Where the name is
    /// not said, "(key 99)" is the only thing naming the record and stays.
    /// </summary>
    private string ByName(string text)
    {
        if (_records.Count == 0) return text;
        var sentences = SentenceSplit().Split(text);
        for (var i = 0; i < sentences.Length; i++)
            foreach (var (name, key, label) in _records)
            {
                var s = sentences[i];
                if (s.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var k = Regex.Escape(key);
                s = Regex.Replace(s, @"\s*\((?:key|id|record)?\s*[:=]?\s*#?" + k + @"\)", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var quoted = @"[""“'‘]?" + Regex.Escape(name) + @"[""”'’]?";
                if (label is { Length: > 0 })
                    s = Regex.Replace(s, @"(?<![\w])" + Regex.Escape(label) + @"\s+(?=" + quoted + ")", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                s = Regex.Replace(s, @"[""“'‘]" + Regex.Escape(name) + @"[""”'’]", name, RegexOptions.CultureInvariant);
                sentences[i] = s;
            }
        return string.Concat(sentences);
    }

    [GeneratedRegex(@"(?<=[.!?]\s+|\n)")]
    private static partial Regex SentenceSplit();

    private static IEnumerable<string> WireFieldsOf(params Type[] types) =>
        types.SelectMany(t => t.GetProperties()).Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Where(n => InnerHump().IsMatch(n));

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex CamelWords();

    [GeneratedRegex(@"[a-z0-9][A-Z]")]
    private static partial Regex InnerHump();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[ \t]+([,.;:!?)])")]
    private static partial Regex SpaceBeforePunct();

    /// <summary>No digit and no true/false: nothing in it could be a fact.</summary>
    [GeneratedRegex(@"^(?!.*\d)(?!.*\b(?:true|false)\b).*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Factless();

    [GeneratedRegex(@"\(\s*[:,;.\-]+\s*")]
    private static partial Regex ParenLead();

    [GeneratedRegex(@"\s*[:,;\-]+\s*\)")]
    private static partial Regex ParenTail();

    [GeneratedRegex(@"\s*\(\s*\)")]
    private static partial Regex EmptyParens();

    [GeneratedRegex(@"(^|[.!?:]\s+|\n\s*[-•*]?\s*)$")]
    private static partial Regex SentenceEnd();
}
