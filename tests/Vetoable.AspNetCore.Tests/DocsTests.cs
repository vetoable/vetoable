using System.Text.RegularExpressions;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// The customer docs stay true (product map §8 D): every code block marked <c>&lt;!-- snippet: path#name --&gt;</c> is the code
/// built in samples/QuickStart; every relative link points at a file that exists; "undo" appears only in the glossary and in code.
/// </summary>
public partial class DocsTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    /// <summary>README and the docs people read; the ADRs and the architecture notes are the developers' record.</summary>
    public static TheoryData<string> CustomerDocs()
    {
        var data = new TheoryData<string>();
        data.Add("README.md");
        foreach (var dir in new[] { "docs", "docs/reference", "docs/recipes", "docs/questions" })
            foreach (var f in Directory.GetFiles(Path.Combine(Root, dir), "*.md").Order(StringComparer.Ordinal))
                data.Add(Path.GetRelativePath(Root, f).Replace('\\', '/'));
        return data;
    }

    [Theory, MemberData(nameof(CustomerDocs))]
    public void Every_snippet_is_the_code_CI_builds(string doc)
    {
        var text = Read(doc);
        foreach (Match m in Snippet().Matches(text))
        {
            var (path, name) = (m.Groups["path"].Value, m.Groups["name"].Success ? m.Groups["name"].Value : null);
            Assert.True(File.Exists(Path.Combine(Root, path)), $"{doc}: {path} does not exist");
            Assert.Equal(Region(path, name), Lines(m.Groups["code"].Value));
        }
    }

    [Theory, MemberData(nameof(CustomerDocs))]
    public void Every_relative_link_points_at_a_file(string doc)
    {
        var dir = Path.GetDirectoryName(Path.Combine(Root, doc))!;
        var broken = Link().Matches(WithoutCode(Read(doc)))
            .Select(m => m.Groups["target"].Value)
            .Where(t => !t.Contains("://") && !t.StartsWith('#') && !t.StartsWith("mailto:"))
            .Select(t => t.Split('#')[0])
            .Where(t => t.Length > 0 && !File.Exists(Path.Combine(dir, t)) && !Directory.Exists(Path.Combine(dir, t)))
            .ToList();
        Assert.True(broken.Count == 0, $"{doc}: broken links {string.Join(", ", broken)}");
    }

    [Theory, MemberData(nameof(CustomerDocs))]
    public void Undo_is_said_take_back_outside_the_glossary_and_code(string doc)
    {
        if (doc == "docs/glossary.md") return;
        // One page is titled with the word people search for; the page itself says "take back". Its title, where it is a title or a link, is not prose about the product.
        var prose = WithoutTheQuestionThatSaysUndo(WithoutCode(Read(doc)));
        Assert.True(!Undo().IsMatch(prose), $"{doc} says undo: write \"take back\" (docs/glossary.md)");
    }

    [Fact]
    public void The_map_for_assistants_points_at_files_and_the_readme_hands_over_the_prompt()
    {
        var map = Read("llms.txt");
        Assert.StartsWith("# Vetoable", map);
        var broken = Link().Matches(map).Select(m => m.Groups["target"].Value)
            .Where(t => !t.Contains("://") && !File.Exists(Path.Combine(Root, t)) && !Directory.Exists(Path.Combine(Root, t))).ToList();
        Assert.True(broken.Count == 0, $"llms.txt: broken links {string.Join(", ", broken)}");
        var readme = Read("README.md");
        Assert.Contains("## Set up with your AI assistant", readme);
        Assert.Contains("vetoable init", readme[readme.IndexOf("## Set up with your AI assistant", StringComparison.Ordinal)..]);
        Assert.Contains("[`llms.txt`](llms.txt)", readme);
    }

    /// <summary>
    /// Nothing is published yet, and three files say so, each in one marked block that the release checklist (step 7c) flips on
    /// publication day. A block holds either today's words or exactly the checklist's replacement; outside the blocks nothing
    /// says "not published" or "published", so the flip cannot leave a stale sentence behind.
    /// </summary>
    [Theory]
    [InlineData("README.md", "**Status:** v0.1 in development — not for production yet. The packages are not on nuget.org yet")]
    [InlineData("llms.txt", "Status: v0.1 in development, not for production yet. The packages are not on nuget.org yet")]
    [InlineData("docs/limits.md", "- .NET Framework and EF6 are not supported yet.")]
    public void Nothing_claims_publication_outside_the_status_blocks(string doc, string today)
    {
        var text = Read(doc);
        var blocks = StatusBlock().Matches(text);
        Assert.True(blocks.Count == 1, $"{doc}: expected one release-status block, found {blocks.Count}");
        var block = blocks[0].Groups["body"].Value.Trim();
        var checklist = Read("docs/release/publish-checklist.md");
        var step = checklist[checklist.IndexOf("## 7c. Flip the status blocks", StringComparison.Ordinal)..];
        var replacement = Regex.Match(step, "`" + Regex.Escape(doc) + "`:\n\n```\\w*\n(?<text>.*?)\n```", RegexOptions.Singleline).Groups["text"].Value;
        Assert.True(replacement.Length > 0, $"publish-checklist.md, step 7c: no replacement text for {doc}");
        Assert.True(block.StartsWith(today, StringComparison.Ordinal) || block == replacement, $"{doc}: the status block is neither today's nor the checklist's:\n{block}");

        var outside = text.Replace(blocks[0].Value, "");
        foreach (var phrase in new[] { "not on nuget.org yet", "v0.1 in development", "first preview is published", "are on nuget.org", "0.1.0-preview", "EF6 are not supported", "Entity Framework 6: in progress", "Entity Framework 6: planned next" })
            Assert.True(!outside.Contains(phrase, StringComparison.OrdinalIgnoreCase), $"{doc} says \"{phrase}\" outside its release-status block");
    }

    /// <summary>
    /// .NET Framework and EF6: said once in the README, in the status block, in the words of docs/limits.md, and the prerequisites
    /// point at it. Not a second sentence under "Before you start": on publication day step 7c replaces the block (its text has the
    /// .NET Framework line already), and a sentence outside it would be left saying the opposite.
    /// </summary>
    [Fact]
    public void The_readme_says_before_the_first_step_that_net_framework_and_ef6_are_not_supported_yet()
    {
        const string sentence = ".NET Framework and EF6 are not supported yet. If you need them, write to us (hello@vetoable.dev); that is how it gets prioritised.";
        var readme = Read("README.md");
        var block = StatusBlock().Match(readme).Groups["body"].Value;
        var checklist = Read("docs/release/publish-checklist.md");
        var replacement = Regex.Match(checklist[checklist.IndexOf("## 7c. Flip the status blocks", StringComparison.Ordinal)..], "`README.md`:\n\n```\\w*\n(?<text>.*?)\n```", RegexOptions.Singleline).Groups["text"].Value;
        Assert.Contains(".NET Framework 4.8 with Entity Framework 6: planned next after this release", replacement); // what the block says from publication day
        Assert.True(block.Contains(sentence, StringComparison.Ordinal) || block == replacement, block);
        if (block != replacement) Assert.Contains("- " + sentence, Read("docs/limits.md")); // the same words in both places
        Assert.True(readme.IndexOf(block, StringComparison.Ordinal) < readme.IndexOf("## Before you start", StringComparison.Ordinal)); // read before the first step
        var prerequisites = readme[readme.IndexOf("## Before you start", StringComparison.Ordinal)..readme.IndexOf("**What needs a key", StringComparison.Ordinal)];
        Assert.Contains("| Not .NET Framework, not Entity Framework 6 | Where they stand is in the status at the top of this page. |", prerequisites);
    }

    [Fact]
    public void The_checklists_replacement_text_names_the_version_the_prerelease_installs_and_net_framework()
    {
        var checklist = Read("docs/release/publish-checklist.md");
        var step = checklist[checklist.IndexOf("## 7c. Flip the status blocks", StringComparison.Ordinal)..];
        Assert.Equal(2, Regex.Matches(step, Regex.Escape("version 0.1.0-preview.1, a preview")).Count);        // README, llms.txt
        Assert.Equal(2, Regex.Matches(step, Regex.Escape("dotnet tool install --global Vetoable.Cli --prerelease")).Count);
        Assert.Equal(3, Regex.Matches(step, Regex.Escape(".NET Framework 4.8 with Entity Framework 6: planned next after this release")).Count); // and docs/limits.md
        Assert.DoesNotContain("in progress", step); // no code for it exists yet: planned, not started
    }

    /// <summary>One spelling of the tool: the global tool's command is `vetoable`; `dotnet vetoable` does not exist for it.</summary>
    [Fact]
    public void The_tool_is_spelled_vetoable_everywhere()
    {
        var wrong = new List<string>();
        foreach (var dir in new[] { "src", "docs", "samples", "tests", "web/packages", "openapi", "schema", ".github" })
            foreach (var f in Directory.EnumerateFiles(Path.Combine(Root, dir), "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(Root, f).Replace('\\', '/');
                if (rel.Split('/').Any(p => p is "bin" or "obj" or "node_modules" or "dist" or "coverage" or "TestResults") || rel.EndsWith("DocsTests.cs", StringComparison.Ordinal)) continue;
                if (Path.GetExtension(f) is not (".cs" or ".md" or ".txt" or ".json" or ".yml" or ".csproj" or ".props" or ".targets" or ".ts" or ".py" or ".razor")) continue;
                if (File.ReadAllText(f).Contains("dotnet " + "vetoable", StringComparison.Ordinal)) wrong.Add(rel);
            }
        foreach (var f in new[] { "README.md", "llms.txt", "CONTRIBUTING.md", "SECURITY.md" })
            if (Read(f).Contains("dotnet " + "vetoable", StringComparison.Ordinal)) wrong.Add(f);
        Assert.True(wrong.Count == 0, "write `vetoable ...`, not `dotnet " + "vetoable ...` (a global tool): " + string.Join(", ", wrong));
        Assert.Contains("<ToolCommandName>vetoable</ToolCommandName>", Read("src/Vetoable.Cli/Vetoable.Cli.csproj"));
    }

    /// <summary>The README's order: an app first, then the install that needs its project; the clone before the demo.</summary>
    [Fact]
    public void The_README_makes_the_app_before_the_install_and_clones_before_the_demo()
    {
        var readme = Read("README.md");
        int At(string s) { var i = readme.IndexOf(s, StringComparison.Ordinal); Assert.True(i >= 0, "README.md: no " + s); return i; }
        Assert.True(At("**No app yet?**") < At("**1. Install.**"));
        Assert.True(At("dotnet new webapi -n Shop\ncd Shop\n") < At("\ndotnet add package Vetoable.EntityFrameworkCore --prerelease\n")); // the command of step 1 on its own line, not its mention in the status block
        Assert.True(At("export PATH=\"$PATH:$HOME/.dotnet/tools\"") < At("**2. Mark a method**")); // at the install step, and again in the table
        Assert.Equal(2, Regex.Matches(readme, Regex.Escape("export PATH=\"$PATH:$HOME/.dotnet/tools\"")).Count);
        var address = Regex.Match(Read("src/Directory.Build.props"), "<VetoableRepoUrl[^>]*>(?<url>[^<]+)<").Groups["url"].Value;
        Assert.True(At($"git clone {address}.git\ncd {address[(address.LastIndexOf('/') + 1)..]}/samples/NorthwindOps\n") < At("\ndotnet run -- --environment Development --urls http://localhost:5080\n"));
        Assert.DoesNotContain("Marcus and Nora: open", readme); // the demo's $50 refund needs one approval (RefundApprovalPolicy)
    }

    /// <summary>
    /// One form of every command for bash, zsh, the Windows Command Prompt and Windows PowerShell 5.1 (the README walk on
    /// Windows): no single quotes (cmd does not take them: the header was not sent and the answer was 401), no backslash at the
    /// end of a line, no "&&" (not PowerShell 5.1), and a request body in a file sent with -d "@name.json" (inline JSON loses its
    /// quotes in PowerShell 5.1; a bare @name is PowerShell's own syntax), each such file shown as a json block before its command.
    /// </summary>
    [Fact]
    public void The_READMEs_commands_are_typed_the_same_in_every_shell()
    {
        var readme = Read("README.md");
        var commands = Regex.Matches(readme, @"```bash\n(?<code>.*?)```", RegexOptions.Singleline).SelectMany(b => b.Groups["code"].Value.Split('\n'))
            .Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(3, commands.Count(l => l.StartsWith("curl ", StringComparison.Ordinal))); // /meta, the suggestion, the demo's chat
        foreach (var line in commands)
        {
            Assert.True(!line.EndsWith('\\'), $"README.md: a command continues on the next line (not cmd, not PowerShell): {line}");
            Assert.True(!line.Contains("&&", StringComparison.Ordinal), $"README.md: && is not Windows PowerShell 5.1; one command per line: {line}");
            if (!line.StartsWith("curl ", StringComparison.Ordinal)) continue;
            Assert.True(!line.Contains('\''), $"README.md: single quotes are not quotes in cmd: {line}");
            Assert.Contains(" http://localhost:", line); // the address in full
            var body = Regex.Match(line, @" -d (?<body>\S+)");
            if (!body.Success) continue;
            var file = Regex.Match(body.Groups["body"].Value, "^\"@(?<name>[\\w-]+\\.json)\"$");
            Assert.True(file.Success, $"README.md: a body is a file, sent as -d \"@name.json\": {line}");
            Assert.Contains("-H \"Content-Type: application/json\"", line);
            var shown = readme.IndexOf($"`{file.Groups["name"].Value}`", StringComparison.Ordinal);
            Assert.True(shown >= 0 && shown < readme.IndexOf(line, StringComparison.Ordinal), $"README.md: {file.Groups["name"].Value} is not shown before the command that sends it");
        }
        Assert.Contains("in Windows PowerShell type `curl.exe` instead of `curl`", readme);
        Assert.DoesNotMatch(@"-H '", readme.Replace("`-H 'If-Match: \\\"v3\\\"'`", "")); // one PowerShell-only spelling, said to be that
    }

    [Fact]
    public void The_snippets_exist() // the quick start is checked, not silently skipped
    {
        Assert.Contains("<!-- snippet: samples/QuickStart/Program.cs#quick-start -->", Read("README.md"));
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

    /// <summary>The question as people ask it (docs/questions/audit-log-and-undo-for-ai-agent-changes.md); everywhere else the docs say "take back".</summary>
    private const string TheQuestionThatSaysUndo = "Audit log and undo for changes made by an AI agent";

    /// <summary>The text without that question and without the targets of links: a file's name (its page, ADR 0009's) is an address, not prose.</summary>
    private static string WithoutTheQuestionThatSaysUndo(string text) =>
        Link().Replace(text, "]()").Replace(TheQuestionThatSaysUndo, "");

    private static string Region(string path, string? name)
    {
        var lines = Read(path).Split('\n').ToList();
        // A whole file is quoted without the marker lines of the regions other pages quote from it.
        if (name is null) return string.Join("\n", lines.Where(l => !l.Trim().StartsWith("// snippet: ", StringComparison.Ordinal) && l.Trim() != "// end snippet")).TrimEnd('\n');
        var start = lines.FindIndex(l => l.Trim() == $"// snippet: {name}");
        Assert.True(start >= 0, $"{path}: no '// snippet: {name}'");
        var end = lines.FindIndex(start + 1, l => l.Trim() == "// end snippet");
        var body = lines.GetRange(start + 1, end - start - 1);
        var indent = body.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        return string.Join("\n", body.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    private static string Lines(string code) => code.TrimEnd('\n');

    /// <summary>The text without fenced blocks and `inline code`: names in code (`undo`, `[AgentAction(Undo = ...)]`) are API.</summary>
    private static string WithoutCode(string text) => InlineCode().Replace(Fence().Replace(text, ""), "");

    [GeneratedRegex(@"<!-- snippet: (?<path>[^#\s]+)(#(?<name>[\w-]+))? -->\n```\w*\n(?<code>.*?)```", RegexOptions.Singleline)]
    private static partial Regex Snippet();

    [GeneratedRegex(@"<!-- release-status:start[^>]*-->\n(?<body>.*?)\n<!-- release-status:end -->", RegexOptions.Singleline)]
    private static partial Regex StatusBlock();

    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\bundo\b", RegexOptions.IgnoreCase)]
    private static partial Regex Undo();

    [GeneratedRegex(@"```.*?```", RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex InlineCode();
}
