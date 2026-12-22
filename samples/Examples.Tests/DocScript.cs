using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Examples.Tests;

/// <summary>
/// Runs the commands a docs page shows, as a reader would type them, against the page's example app, and expects the answers
/// the page shows. The page is read from the repository, never copied here.
/// <list type="bullet">
/// <item>Every <c>```bash</c> block of the page is run, top to bottom. A trailing backslash continues a command.</item>
/// <item><c>curl</c> lines are sent to the app (<c>-X</c>, <c>-H</c>, <c>-d</c>; <c>-o /dev/null -w '%{http_code}\n'</c> answers the status alone).
/// The address must be the page's own, http://localhost:5178.</item>
/// <item>The <c>#</c> lines right under a command are what the reader should see: the pieces between <c>...</c> and
/// <c>&lt;placeholders&gt;</c> must all be in the answer, in that order. A command without such a line fails the test.</item>
/// <item><c>NAME=&lt;the "id" in the answer above&gt;</c> keeps that value of the last answer; <c>$NAME</c> in a later command is replaced by it.</item>
/// <item><c>cd</c> and <c>dotnet run</c> lines are checked against the example's folder and the one run command every page uses.</item>
/// </list>
/// </summary>
public static partial class DocScript
{
    public const string Address = "http://localhost:5178";
    public const string RunCommand = "dotnet run -- --environment Development --urls http://localhost:5178";

    public static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    public static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

    /// <summary>The example a page names in its <c>&lt;!-- example: samples/Examples/Name --&gt;</c> line, or null.</summary>
    public static string? ExampleOf(string doc) => Example().Match(Read(doc)) is { Success: true } m ? m.Groups["path"].Value : null;

    /// <summary>The page's commands, run; every answer by the order of its command. <paramref name="after"/> is told after each command: its number from 1, and its answer.</summary>
    public static async Task<IReadOnlyList<string>> RunAsync(string doc, HttpClient app, Func<int, string, Task>? after = null)
    {
        var text = Read(doc);
        var example = ExampleOf(doc) ?? throw new Xunit.Sdk.XunitException($"{doc}: no <!-- example: samples/Examples/... --> line");
        Assert.True(Directory.Exists(Path.Combine(Root, example)), $"{doc}: {example} does not exist");
        var answers = new List<string>();
        var variables = new Dictionary<string, string>();
        string? last = null;
        var ran = false;
        foreach (Match block in Bash().Matches(text))
        {
            var lines = Commands(block.Groups["code"].Value);
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.StartsWith('#')) continue; // a comment that follows no command
                if (line.StartsWith("cd ", StringComparison.Ordinal)) { Assert.Equal("cd " + example, line); continue; }
                if (line.StartsWith("dotnet ", StringComparison.Ordinal)) { Assert.Equal(RunCommand, line); ran = true; continue; }
                if (Assignment().Match(line) is { Success: true } set)
                {
                    Assert.True(last is not null, $"{doc}: `{line}` follows no answer");
                    var value = Regex.Match(last!, "\"" + Regex.Escape(set.Groups["property"].Value) + "\"\\s*:\\s*\"(?<v>[^\"]+)\"");
                    Assert.True(value.Success, $"{doc}: `{line}`: the answer above has no \"{set.Groups["property"].Value}\":\n{last}");
                    variables[set.Groups["name"].Value] = value.Groups["v"].Value;
                    continue;
                }
                Assert.True(line.StartsWith("curl ", StringComparison.Ordinal), $"{doc}: the test does not know how to run `{line}`");
                var expected = new List<string>();
                while (i + 1 < lines.Count && lines[i + 1].StartsWith("# ", StringComparison.Ordinal)) expected.Add(lines[++i][2..]);
                Assert.True(expected.Count > 0, $"{doc}: `{line}` shows no answer (a `# ...` line under it)");
                last = await CurlAsync(doc, line, variables, app);
                answers.Add(last);
                var at = 0;
                foreach (var piece in expected.SelectMany(e => Gap().Split(e)).Select(p => p.Trim()).Where(p => p.Length > 0))
                {
                    var found = last.IndexOf(piece, at, StringComparison.Ordinal);
                    Assert.True(found >= 0, $"{doc}: after `{line}` the page shows\n  {piece}\nbut the answer was\n  {last}");
                    at = found + piece.Length;
                }
                if (after is not null) await after(answers.Count, last);
            }
        }
        Assert.True(ran, $"{doc}: no `{RunCommand}` line");
        Assert.True(answers.Count > 0, $"{doc}: no curl command to run");
        return answers;
    }

    private static async Task<string> CurlAsync(string doc, string line, Dictionary<string, string> variables, HttpClient app)
    {
        var words = Words(line, variables);
        var (method, url, body, statusOnly) = ((string?)null, (string?)null, (string?)null, false);
        var headers = new List<(string Name, string Value)>();
        for (var i = 1; i < words.Count; i++)
            switch (words[i])
            {
                case "-s": break;
                case "-X": method = words[++i]; break;
                case "-H": var h = words[++i].Split(':', 2); headers.Add((h[0].Trim(), h[1].Trim())); break;
                case "-d": body = words[++i]; break;
                case "-o": Assert.Equal("/dev/null", words[++i]); break;
                case "-w": Assert.Equal("%{http_code}\\n", words[++i]); statusOnly = true; break;
                default:
                    Assert.True(url is null && words[i].StartsWith(Address + "/", StringComparison.Ordinal), $"{doc}: `{words[i]}` in `{line}` is not an address of {Address} or an option the test knows");
                    url = words[i][Address.Length..];
                    break;
            }
        Assert.True(url is not null, $"{doc}: `{line}` names no address");
        using var request = new HttpRequestMessage(new HttpMethod(method ?? (body is null ? "GET" : "POST")), url);
        var contentType = headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType ?? "application/x-www-form-urlencoded"); // what curl sends for -d
        }
        foreach (var (name, value) in headers.Where(h => !h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            Assert.True(request.Headers.TryAddWithoutValidation(name, value), $"{doc}: header {name}");
        using var response = await app.SendAsync(request);
        return statusOnly ? $"{(int)response.StatusCode}\n" : await response.Content.ReadAsStringAsync();
    }

    /// <summary>The block's lines; a trailing backslash joins a command with its next line.</summary>
    private static List<string> Commands(string code)
    {
        var (lines, joined) = (new List<string>(), "");
        foreach (var raw in code.Split('\n'))
        {
            joined += joined.Length > 0 ? " " + raw.Trim() : raw.Trim();
            if (joined.EndsWith('\\')) { joined = joined[..^1].TrimEnd(); continue; }
            if (joined.Length > 0) lines.Add(joined);
            joined = "";
        }
        return lines;
    }

    /// <summary>A command's words as a shell splits them: '...' as it is, "..." and bare words with $NAME replaced.</summary>
    private static List<string> Words(string line, Dictionary<string, string> variables)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var open = false;
        string Substituted(string s) => Variable().Replace(s, m => variables.TryGetValue(m.Groups["name"].Value, out var v) ? v
            : throw new Xunit.Sdk.XunitException($"`{line}` uses ${m.Groups["name"].Value}, which no line above sets"));
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\'' || c == '"')
            {
                var end = line.IndexOf(c, i + 1);
                if (end < 0) throw new Xunit.Sdk.XunitException($"`{line}`: a quote is not closed");
                var inside = line[(i + 1)..end];
                word.Append(c == '\'' ? inside : Substituted(inside));
                open = true;
                i = end;
            }
            else if (char.IsWhiteSpace(c)) { if (open) words.Add(word.ToString()); word.Clear(); open = false; }
            else
            {
                var end = i;
                while (end < line.Length && !char.IsWhiteSpace(line[end]) && line[end] != '\'' && line[end] != '"') end++;
                word.Append(Substituted(line[i..end]));
                open = true;
                i = end - 1;
            }
        }
        if (open) words.Add(word.ToString());
        return words;
    }

    /// <summary>The lines of the page's <c>&lt;!-- log: ... --&gt;</c> block: what the reader should find in the app's log.</summary>
    public static IReadOnlyList<string> LogLines(string doc)
    {
        var block = LogBlock().Match(Read(doc));
        Assert.True(block.Success, $"{doc}: no <!-- log: ... --> block");
        return block.Groups["text"].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Whether a log line is the line the page shows: its pieces around <c>&lt;placeholders&gt;</c>, in order.</summary>
    public static bool Shows(string logLine, string shown)
    {
        var at = 0;
        foreach (var piece in Gap().Split(shown).Where(p => p.Length > 0))
        {
            var found = logLine.IndexOf(piece, at, StringComparison.Ordinal);
            if (found < 0) return false;
            at = found + piece.Length;
        }
        return true;
    }

    /// <summary>Every customer page that names an example: the pages the tests of this project must run.</summary>
    public static IReadOnlyList<string> PagesWithExamples() =>
        Directory.EnumerateFiles(Path.Combine(Root, "docs"), "*.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/')).Where(d => ExampleOf(d) is not null).Order(StringComparer.Ordinal).ToList();

    [GeneratedRegex(@"<!-- log: samples/Examples/\w+ -->\n```text\n(?<text>.*?)```", RegexOptions.Singleline)]
    private static partial Regex LogBlock();

    [GeneratedRegex(@"<!-- example: (?<path>samples/Examples/\w+) -->")]
    private static partial Regex Example();

    [GeneratedRegex(@"```bash\n(?<code>.*?)```", RegexOptions.Singleline)]
    private static partial Regex Bash();

    [GeneratedRegex("""^(?<name>[A-Z]+)=<the "(?<property>\w+)" in the answer above>$""")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"\$(?<name>[A-Z]+)")]
    private static partial Regex Variable();

    [GeneratedRegex(@"\.\.\.|<[^<>]+>")]
    private static partial Regex Gap();
}
