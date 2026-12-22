using System.Text.RegularExpressions;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// The pages a reader finds by their question (docs/questions, docs/recipes/side-effects.md) and the pages that lead to them.
/// Their code is never free text: every block is a snippet of a file CI compiles, or a command that samples/Examples.Tests runs
/// against the page's example app, or the log lines that test finds in the app's log.
/// </summary>
public partial class DocsTests
{
    /// <summary>The five questions, word for word: the title of each page, and its link in the README, the docs index and llms.txt.</summary>
    public static TheoryData<string, string> Questions() => new()
    {
        { "docs/questions/human-approval-for-ai-agent-database-writes-in-dotnet.md", "Human approval for AI agent database writes in .NET" },
        { "docs/questions/dry-run-preview-ef-core-change-before-savechanges.md", "Dry run / preview an EF Core change before SaveChanges is committed" },
        { "docs/questions/audit-log-and-undo-for-ai-agent-changes.md", TheQuestionThatSaysUndo },
        { "docs/questions/mcp-server-for-ef-core-app-with-approval.md", "MCP server for an EF Core app with approval" },
        { "docs/questions/two-person-approval-maker-checker-aspnet-core.md", "Two-person approval (maker-checker) for data changes in ASP.NET Core" },
    };

    [Theory, MemberData(nameof(Questions))]
    public void A_question_page_is_titled_with_the_question_and_linked_from_the_README_the_index_and_the_map(string doc, string question)
    {
        var page = Read(doc);
        Assert.StartsWith($"# {question}\n", page);
        Assert.Contains("**Short answer.**", page);
        Assert.Contains("## A complete example", page);
        Assert.Contains("## Limits", page);
        Assert.Contains($"[{question}]({doc})", Read("README.md"));
        Assert.Contains($"[{question}]({doc["docs/".Length..]})", Read("docs/index.md"));
        Assert.Contains($"]({doc}): {question}", Read("llms.txt"));
    }

    [Fact]
    public void Every_file_under_docs_questions_is_one_of_the_questions()
    {
        var files = Directory.GetFiles(Path.Combine(Root, "docs/questions"), "*.md").Select(f => "docs/questions/" + Path.GetFileName(f)).Order(StringComparer.Ordinal);
        Assert.Equal(((IEnumerable<object[]>)Questions()).Select(q => (string)q[0]).Order(StringComparer.Ordinal), files);
    }

    /// <summary>The pages whose every code block is checked: the questions, the side-effects recipe, the pages added with them, and the extension points.</summary>
    public static TheoryData<string> CheckedPages()
    {
        var data = new TheoryData<string>();
        foreach (var q in (IEnumerable<object[]>)Questions()) data.Add((string)q[0]);
        foreach (var doc in new[] { "docs/recipes/side-effects.md", "docs/reference/execution-context.md", "docs/index.md", "docs/free-core-and-pro.md", "docs/extending.md", "docs/recipes/app-outbox.md", "docs/reference/vetoable-json.md" }) data.Add(doc);
        return data;
    }

    /// <summary>
    /// No free text in a code block: a block is the snippet its marker names (compared by <see cref="Every_snippet_is_the_code_CI_builds"/>),
    /// or a bash block of a page that names its example (run by samples/Examples.Tests, which fails for a page it does not run),
    /// or the log block of such a page (the same test finds those lines in the app's log), or a piece of vetoable.json under a
    /// <c>&lt;!-- vetoable-json: name --&gt;</c> line (samples/Examples.Tests starts an app with it, and fails for a piece it does not use).
    /// </summary>
    [Theory, MemberData(nameof(CheckedPages))]
    public void Every_code_block_of_a_checked_page_is_compiled_or_run(string doc)
    {
        var text = Read(doc);
        var example = Regex.Match(text, @"<!-- example: (?<path>samples/Examples/\w+) -->");
        if (example.Success) Assert.True(File.Exists(Path.Combine(Root, example.Groups["path"].Value, "Program.cs")), $"{doc}: {example.Groups["path"].Value} has no Program.cs");
        foreach (Match block in Regex.Matches(text, @"(?<before>[^\n]*)\n```(?<lang>\w*)\n.*?```", RegexOptions.Singleline))
        {
            var (before, lang) = (block.Groups["before"].Value, block.Groups["lang"].Value);
            var ok = before.StartsWith("<!-- snippet: ", StringComparison.Ordinal)
                     || lang == "bash" && example.Success
                     || lang == "text" && example.Success && before == $"<!-- log: {example.Groups["path"].Value} -->"
                     || lang is "jsonc" or "json" && Regex.IsMatch(before, @"^<!-- vetoable-json: [\w-]+ -->$");
            Assert.True(ok, $"{doc}: a ```{lang} block is neither a snippet, nor a command of the page's example, nor its log, nor a named piece of vetoable.json:\n{block.Value[..Math.Min(200, block.Value.Length)]}");
        }
        // A page with an example shows the whole app: its Program.cs and its DbContext and action, as whole files.
        if (example.Success)
            foreach (var file in new[] { "Program.cs", "Shop.cs", "appsettings.json" })
                Assert.Contains($"<!-- snippet: {example.Groups["path"].Value}/{file} -->", text);
    }

    /// <summary>
    /// One section of a page that is not checked as a whole (docs/limits.md is mostly prose): its code blocks are snippets of a
    /// file CI compiles and named pieces of vetoable.json, which samples/Examples.Tests runs.
    /// </summary>
    [Theory]
    [InlineData("docs/limits.md", "## Interceptors and entities that stamp time or user", 3)]
    public void Every_code_block_of_a_checked_section_is_compiled_or_run(string doc, string heading, int blocks)
    {
        var text = Read(doc);
        var at = text.IndexOf($"\n{heading}\n", StringComparison.Ordinal);
        Assert.True(at >= 0, $"{doc}: no section '{heading}'");
        var section = text[(at + 1)..];
        section = section[..(section.IndexOf("\n## ", heading.Length, StringComparison.Ordinal) is var end and >= 0 ? end : section.Length)];
        var found = Regex.Matches(section, @"(?<before>[^\n]*)\n```(?<lang>\w*)\n.*?```", RegexOptions.Singleline);
        Assert.Equal(blocks, found.Count);
        foreach (Match block in found)
            Assert.True(block.Groups["before"].Value.StartsWith("<!-- snippet: ", StringComparison.Ordinal) || Regex.IsMatch(block.Groups["before"].Value, @"^<!-- vetoable-json: [\w-]+ -->$"),
                $"{doc}, {heading}: a block is neither a snippet nor a named piece of vetoable.json:\n{block.Value[..Math.Min(200, block.Value.Length)]}");
    }

    /// <summary>The product's words (docs/glossary.md), and nothing about another product, in the prose of the checked pages.</summary>
    [Theory, MemberData(nameof(CheckedPages))]
    public void A_checked_page_says_suggestion_approve_and_take_back(string doc)
    {
        var prose = WithoutTheQuestionThatSaysUndo(WithoutCode(Read(doc)));
        foreach (var word in new[] { "pull request", "merge", "revert", "undo", "Hangfire" })
            Assert.True(!Regex.IsMatch(prose, $@"\b{Regex.Escape(word)}", RegexOptions.IgnoreCase), $"{doc} says \"{word}\"");
        Assert.True(!Regex.IsMatch(prose, @"\bcommit(s|ted)? (a|the) (suggestion|change)\b", RegexOptions.IgnoreCase), $"{doc}: a suggestion is applied, not committed");
    }

    /// <summary>docs/index.md is the table of contents: every page under docs/ is on it, once, with a line that says what it is.</summary>
    [Fact]
    public void The_index_lists_every_page_of_the_docs_with_one_line_each()
    {
        var index = Read("docs/index.md");
        var rows = Regex.Matches(index, @"^\| \[(?<title>[^\]]+)\]\((?<target>[^)\s]+\.md)\) \| (?<line>[^|\n]+) \|$", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups["target"].Value, m => m.Groups["line"].Value.Trim());
        var pages = Directory.EnumerateFiles(Path.Combine(Root, "docs"), "*.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(Root, "docs"), f).Replace('\\', '/')).Where(p => p != "index.md").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(pages, rows.Keys.Order(StringComparer.Ordinal));
        foreach (var (page, line) in rows)
            Assert.True(line.Length >= 20 && line.EndsWith('.'), $"docs/index.md: the line for {page} does not say what the page is: \"{line}\"");
        Assert.Contains("[Docs index](docs/index.md)", Read("README.md"));
        Assert.Contains("](docs/index.md)", Read("llms.txt"));
    }

    /// <summary>The page about the free core and Pro says what the README says, and adds no price and no date.</summary>
    [Fact]
    public void The_free_core_page_agrees_with_the_README_and_names_no_price()
    {
        var page = Regex.Replace(Read("docs/free-core-and-pro.md"), @"\s+", " ");
        var readme = Regex.Replace(Read("README.md"), @"\s+", " ");
        Assert.StartsWith("# What is in the free core and what is planned for Pro", page);
        Assert.Contains("The core is under the MIT licence. A version released under MIT stays under MIT.", readme);
        Assert.Contains("The core is under the MIT licence. A version released under MIT stays under MIT.", page);
        Assert.Contains("Pro is a separate paid package, planned and not available yet", readme);
        Assert.Contains("Pro is a separate paid package. It is planned and not available yet", page);
        Assert.Contains("for teams that want the assistant to learn from reviews", readme);
        Assert.Contains("that want the assistant to learn from reviews", page);
        foreach (var free in new[] { "suggest", "dry run", "diff", "approve", "apply", "audit", "take back", "the tools", "the console", "the review record" })
        {
            Assert.Contains(free, readme[readme.IndexOf("## Free core and Pro", StringComparison.Ordinal)..readme.IndexOf("## Before you start", StringComparison.Ordinal)]);
            Assert.Contains(free, page);
        }
        Assert.Contains("[What is in the free core and what is planned for Pro](docs/free-core-and-pro.md)", readme);
        Assert.DoesNotMatch(@"[$€£]|\bUSD\b|\bper (seat|month|year)\b|\b20\d\d\b|\bQ[1-4]\b", page);
    }

    /// <summary>
    /// The examples sign people in with the README's trial sign-in, so a reader who knows one knows the other: the shared class is
    /// the README's snippet line for line, and every example's Program.cs holds the README's registration and pipeline lines.
    /// </summary>
    [Fact]
    public void The_examples_use_the_READMEs_trial_sign_in_as_it_is()
    {
        Assert.Equal(Region("samples/QuickStart/TrialSignIn.cs", "trial-sign-in"), Region("samples/Examples/TrialSignIn.cs", "trial-sign-in"));
        var examples = Directory.GetDirectories(Path.Combine(Root, "samples/Examples")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(examples);
        foreach (var example in examples)
        {
            var program = Read($"samples/Examples/{example}/Program.cs");
            Assert.Contains(Region("samples/QuickStart/TrialSignIn.cs", "trial-services"), program);
            Assert.Contains(Region("samples/QuickStart/TrialSignIn.cs", "trial-pipeline"), program);
            Assert.Contains($"<Compile Include=\"..\\TrialSignIn.cs\"", Read($"samples/Examples/{example}/{example}.csproj"));
            Assert.Contains($"samples/Examples/{example}/{example}.csproj", Read("Vetoable.slnx")); // built and tested with everything else
        }
        Assert.Contains("samples/Examples.Tests/Examples.Tests.csproj", Read("Vetoable.slnx"));
    }

    /// <summary>The names in examples and pages are the five the project uses.</summary>
    [Fact]
    public void The_examples_and_their_pages_name_only_the_five_sample_people()
    {
        var allowed = new[] { "sam", "priya", "marcus", "nora", "jordan" };
        var texts = ((IEnumerable<object[]>)CheckedPages()).Select(p => Read((string)p[0]))
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, "samples/Examples"), "*", SearchOption.AllDirectories)
                .Where(f => Path.GetExtension(f) is ".cs" or ".json" && !f.Replace('\\', '/').Split('/').Any(p => p is "bin" or "obj")).Select(File.ReadAllText));
        foreach (var text in texts)
        {
            foreach (Match who in Regex.Matches(text, @"X-Trial-User: (?<name>\w+)|/trial/(?<name>[a-z]+)\b|""(?:Approvers|Auditors)"": \[(?<list>[^\]]*)\]"))
            {
                IEnumerable<string> names = who.Groups["list"].Success ? Regex.Matches(who.Groups["list"].Value, @"\w+").Select(m => m.Value) : new[] { who.Groups["name"].Value };
                foreach (var name in names) Assert.Contains(name, allowed);
            }
        }
    }
}
