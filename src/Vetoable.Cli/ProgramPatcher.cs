using System.Text.RegularExpressions;

namespace Vetoable.Cli;

/// <summary>
/// The one line (ADR 0011 §1): after the app's own <c>AddDbContext&lt;T&gt;(...)</c> statement, the same receiver gets
/// <c>.AddVetoable&lt;T&gt;();</c>. Nothing else in the file changes.
/// </summary>
internal static partial class ProgramPatcher
{
    [GeneratedRegex(@"(?<recv>[\w\.]+)\s*\.\s*AddDbContext(?:Pool|Factory)?\s*<\s*(?<ctx>[\w\.]+)\s*>")]
    private static partial Regex AddDbContext();

    public sealed record Result(string Text, string Context, bool Changed, string Message);

    /// <summary>The contexts the app registers, in the order they appear.</summary>
    public static IReadOnlyList<string> Contexts(string text) => AddDbContext().Matches(Code(text)).Select(m => m.Groups["ctx"].Value).Distinct().ToList();

    public static Result Patch(string text, string? context = null)
    {
        var code = Code(text); // comments, strings and char literals blanked: only code is matched and counted (sprint 4 retro)
        if (code.Contains("AddVetoable<", StringComparison.Ordinal))
            return new(text, context ?? "", false, "AddVetoable is already there: nothing to do.");
        var matches = AddDbContext().Matches(code).Where(m => context is null || m.Groups["ctx"].Value == context || m.Groups["ctx"].Value.EndsWith("." + context)).ToList();
        if (matches.Count == 0)
            throw new InvalidOperationException(context is null ? "No AddDbContext<T>(...) found: tell init which file registers it." : $"No AddDbContext<{context}> found.");
        if (matches.Select(m => m.Groups["ctx"].Value).Distinct().Count() > 1)
            throw new InvalidOperationException("Several DbContexts: choose one with --context " + string.Join(" | ", matches.Select(m => m.Groups["ctx"].Value).Distinct()));
        var m = matches[0];
        if (InsideConditional(text, m.Index))
            throw new InvalidOperationException($"AddDbContext<{m.Groups["ctx"].Value}> is inside #if: add the line by hand where every build gets it.");
        var end = StatementEnd(code, m.Index);
        var lineStart = text.LastIndexOf('\n', m.Index) + 1;
        var indent = new string(text[lineStart..m.Index].TakeWhile(char.IsWhiteSpace).ToArray());
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lineEnd = text.IndexOf('\n', end);
        var insertAt = lineEnd < 0 ? text.Length : lineEnd + 1;
        var line = $"{indent}{m.Groups["recv"].Value}.AddVetoable<{m.Groups["ctx"].Value}>();{newline}";
        var prefix = lineEnd < 0 ? newline : "";
        return new(text[..insertAt] + prefix + line + text[insertAt..], m.Groups["ctx"].Value, true, $"Added: {line.Trim()}");
    }

    /// <summary>An open #if before <paramref name="at"/>.</summary>
    private static bool InsideConditional(string text, int at)
    {
        var depth = 0;
        foreach (var line in text[..at].Split('\n').Select(l => l.TrimStart()))
        {
            if (line.StartsWith("#if", StringComparison.Ordinal)) depth++;
            else if (line.StartsWith("#endif", StringComparison.Ordinal)) depth--;
        }
        return depth > 0;
    }

    /// <summary>The text with comments, strings and char literals replaced by spaces (newlines kept): positions are unchanged.</summary>
    private static string Code(string text)
    {
        var c = text.ToCharArray();
        void Blank(int from, int to) { for (var k = from; k < to && k < c.Length; k++) if (c[k] != '\n') c[k] = ' '; }
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/') { var e = text.IndexOf('\n', i); e = e < 0 ? text.Length : e; Blank(i, e); i = e; }
            else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*') { var e = text.IndexOf("*/", i + 2, StringComparison.Ordinal); e = e < 0 ? text.Length : e + 2; Blank(i, e); i = e - 1; }
            else if (text[i] == '\'') { var e = i + 1; while (e < text.Length && text[e] != '\'') e += text[e] == '\\' ? 2 : 1; Blank(i, e + 1); i = e; }
            else if (text[i] == '"') { var e = SkipString(text, i); Blank(i, e + 1); i = e; }
        }
        return new string(c);
    }

    /// <summary>The ';' that ends the statement starting at <paramref name="from"/>: outside parentheses and braces (in code only).</summary>
    private static int StatementEnd(string text, int from)
    {
        var depth = 0;
        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '{' or '[') depth++;
            else if (c is ')' or '}' or ']') depth--;
            else if (c == ';' && depth == 0) return i;
        }
        throw new InvalidOperationException("The AddDbContext statement has no end.");
    }

    private static int SkipString(string text, int i)
    {
        var verbatim = i > 0 && text[i - 1] == '@';
        for (i++; i < text.Length; i++)
        {
            if (text[i] == '"' && verbatim && i + 1 < text.Length && text[i + 1] == '"') { i++; continue; }
            if (text[i] == '\\' && !verbatim) { i++; continue; }
            if (text[i] == '"') return i;
        }
        return i;
    }
}
