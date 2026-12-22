using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Cli.Tests;

/// <summary>Sprint 4, T9.8 (ADR 0011 §5): init writes one line and vetoable.json, and nothing else.</summary>
public class InitTests
{
    [Fact]
    public void One_line_after_the_apps_own_AddDbContext_statement_whatever_its_shape()
    {
        const string program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddDbContext<ShopContext>(options =>
                options.UseSqlite(builder.Configuration.GetConnectionString("shop") ?? "Data Source=shop.db;x=\"(\""));

            var app = builder.Build();
            """;
        var r = ProgramPatcher.Patch(program);
        Assert.True(r.Changed);
        var lines = r.Text.Split('\n');
        Assert.Equal("builder.Services.AddVetoable<ShopContext>();", lines[3].Trim());
        Assert.Equal(program.Split('\n').Length + 1, lines.Length); // exactly one line more
        var newline = program.Contains("\r\n") ? "\r\n" : "\n"; // the source file may be checked out with CRLF (Windows)
        Assert.Equal(program, r.Text.Replace("builder.Services.AddVetoable<ShopContext>();" + newline, ""));
    }

    [Fact]
    public void A_file_with_CRLF_gets_a_CRLF_line_and_nothing_else_changes()
    {
        // Written with explicit \r\n so it runs the same on every OS (a Windows checkout turns a raw string into CRLF).
        var program = "var builder = WebApplication.CreateBuilder(args);\r\nbuilder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(\"x\"));\r\n\r\nvar app = builder.Build();\r\n";
        var r = ProgramPatcher.Patch(program);
        Assert.True(r.Changed);
        Assert.Equal("var builder = WebApplication.CreateBuilder(args);\r\nbuilder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(\"x\"));\r\n"
            + "builder.Services.AddVetoable<ShopContext>();\r\n\r\nvar app = builder.Build();\r\n", r.Text);
        Assert.DoesNotContain("\n", r.Text.Replace("\r\n", ""));
        // and no final newline: the line is added after a CRLF too
        var bare = ProgramPatcher.Patch("s.AddDbContext<A>(x);");
        Assert.Equal("s.AddDbContext<A>(x);\ns.AddVetoable<A>();\n", bare.Text);
    }

    [Fact]
    public void Startup_style_and_pooled_contexts_keep_their_receiver_and_indent()
    {
        const string startup = "    public void ConfigureServices(IServiceCollection services)\n    {\n        services.AddDbContextPool<App.Data.AppDb>(o => o.UseNpgsql(cs));\n        services.AddControllers();\n    }\n";
        var r = ProgramPatcher.Patch(startup);
        Assert.Contains("        services.AddVetoable<App.Data.AppDb>();\n        services.AddControllers();", r.Text);
    }

    [Fact]
    public void Already_there_changes_nothing_and_two_contexts_need_a_choice()
    {
        Assert.False(ProgramPatcher.Patch("s.AddDbContext<A>(x);\ns.AddVetoable<A>();\n").Changed);
        var ex = Assert.Throws<InvalidOperationException>(() => ProgramPatcher.Patch("s.AddDbContext<A>(x);\ns.AddDbContext<B>(y);\n"));
        Assert.Contains("--context", ex.Message);
        Assert.Contains("s.AddVetoable<B>();", ProgramPatcher.Patch("s.AddDbContext<A>(x);\ns.AddDbContext<B>(y);\n", "B").Text);
    }

    [Fact]
    public void C2_a_verbatim_string_with_doubled_quotes_and_a_semicolon_inside_stays_whole()
    {
        // @"C:\data\": read as a normal string, \" would escape the closing quote and the statement would never end.
        const string program = "builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(@\"Data Source=C:\\data\\\"));\nvar app = builder.Build();\n";
        var r = ProgramPatcher.Patch(program);
        Assert.Contains("data\\\"));\nbuilder.Services.AddVetoable<ShopContext>();\nvar app", r.Text);
    }

    [Fact]
    public void C6_keys_are_never_suggested_even_with_a_personal_name()
    {
        using var db = new KeyDb(new DbContextOptionsBuilder<KeyDb>().UseSqlite("Data Source=:memory:").Options);
        var json = VetoableInit.Suggest(db.Model, null);
        Assert.False(json.Entities.TryGetValue("Account", out var a) && a.Fields.ContainsKey("Email"));
        Assert.True(json.Entities["Account"].Fields["Phone"].Sensitive);
    }

    private sealed class Account { [System.ComponentModel.DataAnnotations.Key] public string Email { get; set; } = ""; public string Phone { get; set; } = ""; }
    private sealed class KeyDb(DbContextOptions<KeyDb> o) : DbContext(o) { public DbSet<Account> Accounts => Set<Account>(); }

    [Fact]
    public void C7_build_output_is_never_read_as_the_apps_code()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "c7-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(dir, "obj"));
        File.WriteAllText(Path.Combine(dir, "Program.cs"), "s.AddDbContext<A>(x);\n");
        File.WriteAllText(Path.Combine(dir, "obj", "Generated.cs"), "s.AddDbContext<B>(y);\n");
        try
        {
            Init.Run(dir, null);
            Assert.Contains("s.AddVetoable<A>();", File.ReadAllText(Path.Combine(dir, "Program.cs")));
            Assert.DoesNotContain("AddVetoable", File.ReadAllText(Path.Combine(dir, "obj", "Generated.cs")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Init_makes_VET010_a_build_error_once()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "vet010-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Program.cs"), "s.AddDbContext<A>(x);\n");
        File.WriteAllText(Path.Combine(dir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        try
        {
            Assert.Contains("VET010", Init.Run(dir, null).Message);
            var csproj = File.ReadAllText(Path.Combine(dir, "App.csproj"));
            Assert.Contains("<WarningsAsErrors>$(WarningsAsErrors);VET010</WarningsAsErrors>", csproj);
            Assert.False(Vet010.MakeError(Path.Combine(dir, "App.csproj"))); // once
            Assert.Equal(csproj, File.ReadAllText(Path.Combine(dir, "App.csproj")));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// The block init adds to the .csproj is written in the file's own line ending (a project made on Windows has CRLF; it used
    /// to get four LF lines), and what stood before &lt;/Project&gt; stays there (the template's blank line used to move above the block).
    /// </summary>
    [Theory]
    [InlineData("\r\n", true)]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    [InlineData("\n", false)]
    public void The_VET010_block_keeps_the_files_line_endings_and_what_stood_before_the_closing_tag(string newline, bool blankLine)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "vet010-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var csproj = Path.Combine(dir, "App.csproj");
        string[] lines = ["<Project Sdk=\"Microsoft.NET.Sdk.Web\">", "", "  <ItemGroup>", "    <PackageReference Include=\"X\" Version=\"1.0.0\" />", "  </ItemGroup>"];
        var tail = (blankLine ? newline : "") + "</Project>" + newline;
        File.WriteAllText(csproj, string.Join(newline, lines) + newline + tail);
        try
        {
            Assert.True(Vet010.MakeError(csproj));
            string[] block = ["  <PropertyGroup>", "    <!-- Vetoable: an action sends only through the outbox (ADR 0018) -->", "    <WarningsAsErrors>$(WarningsAsErrors);VET010</WarningsAsErrors>", "  </PropertyGroup>"];
            Assert.Equal(string.Join(newline, lines.Concat(block)) + newline + tail, File.ReadAllText(csproj));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A file with no line break at all gets the machine's; the closing tag goes on its own line.</summary>
    [Fact]
    public void The_VET010_block_in_a_one_line_project_file_uses_the_machines_line_ending()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "vet010-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var csproj = Path.Combine(dir, "App.csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        try
        {
            Assert.True(Vet010.MakeError(csproj));
            var n = Environment.NewLine;
            Assert.Equal($"<Project Sdk=\"Microsoft.NET.Sdk\">{n}  <PropertyGroup>{n}    <!-- Vetoable: an action sends only through the outbox (ADR 0018) -->{n}    <WarningsAsErrors>$(WarningsAsErrors);VET010</WarningsAsErrors>{n}  </PropertyGroup>{n}</Project>", File.ReadAllText(csproj));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Person { public int Id { get; set; } public string Email { get; set; } = ""; public string PasswordHash { get; set; } = ""; public DateTime CreatedAt { get; set; } public string Note { get; set; } = ""; }
    private sealed class Db(DbContextOptions<Db> o) : DbContext(o) { public DbSet<Person> People => Set<Person>(); }

    [Fact]
    public void Suggestions_name_their_source_and_never_override_what_a_person_wrote()
    {
        using var db = new Db(new DbContextOptionsBuilder<Db>().UseSqlite("Data Source=:memory:").Options);
        var existing = VetoableJson.Parse("""{ "entities": { "Person": { "fields": { "Email": { "sensitive": false, "source": "Jordan: work emails are public here" } } } } }""");
        var json = VetoableInit.Suggest(db.Model, existing);
        var person = json.Entities["Person"];
        Assert.False(person.Fields["Email"].Sensitive);                 // the person's word wins
        Assert.True(person.Fields["PasswordHash"].Hidden);
        Assert.Contains("looks a secret", person.Fields["PasswordHash"].Source);
        Assert.True(person.Fields["CreatedAt"].ReadOnly);
        Assert.False(person.Fields.ContainsKey("Note"));
        Assert.Equal(json.Entities.Count, VetoableJson.Parse(VetoableJson.Write(json)).Entities.Count); // what it writes, it can read
    }

    [Fact]
    public void The_tool_reads_the_line_the_library_prints_when_there_is_nothing_new() =>
        Assert.Equal(VetoableInit.NothingNew, Init.NothingNew);

    /// <summary>The README shows init's output for its own order (step 4 after step 3) and for an app of the reader's: those are the tool's lines.</summary>
    [Fact]
    public void The_README_shows_the_lines_init_prints()
    {
        var readme = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "README.md"))).ReplaceLineEndings("\n");
        var already = ProgramPatcher.Patch("builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(\"x\"));\nbuilder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());\n", null);
        Assert.False(already.Changed);
        Assert.Contains($"Program.cs: {already.Message} Shop.csproj: VET010 (a direct sender in an action class) is now a build error.\n"
            + "Your app was started once (in Development, so its own start-up code ran) to read your model, and stopped.\n" + Init.NothingNewLine + "\n", readme);
        var added = ProgramPatcher.Patch("builder.Services.AddDbContext<CrmContext>(o => o.UseSqlite(\"x\"));\n", null);
        Assert.True(added.Changed);
        Assert.Contains($"Program.cs: {added.Message} Crm.csproj: VET010 (a direct sender in an action class) is now a build error.\n"
            + "Your app was started once (in Development, so its own start-up code ran) to read your model, and stopped.\n"
            + $"Suggestions: /path/to/Crm/vetoable.suggested.json. {Init.NothingIsOn} {Init.KeepByRename}\n", readme);
        Assert.DoesNotContain("nothing is on until you keep it", readme); // the old line, when init wrote into the file the app reads
    }

    private static string Run(string dir, string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file, args) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        // dotnet leaves build servers behind (MSBuild node reuse, the shared Roslyn compiler). They inherit our pipes and keep
        // them open after dotnet itself has exited, so reading to the end would never return. Do not start them.
        psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        psi.Environment["UseSharedCompilation"] = "false";
        psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        using var p = Process.Start(psi)!;
        // Read both pipes at once: reading one to the end first deadlocks when the child fills the other.
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(3)))
        {
            p.Kill(entireProcessTree: true);
            Assert.Fail($"{file} {string.Join(' ', args)} did not finish in 3 minutes");
        }
        // The process has exited; a straggler holding the pipe must not hold the test: take what was written, say so.
        var drained = Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(30));
        var output = drained ? stdout.Result + stderr.Result : "(output pipes still held by a child process after the exit; output not read)";
        Assert.True(p.ExitCode == 0, $"{file} {string.Join(' ', args)}: {output}");
        return output;
    }

    [Fact]
    public async Task On_a_clean_app_init_changes_Program_cs_by_one_line_makes_VET010_an_error_and_writes_the_suggestions_beside_vetoable_json_nothing_else()
    {
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var dir = Path.Combine(AppContext.BaseDirectory, "init-" + Guid.NewGuid().ToString("N")[..8]); // not /var/folders: a symlink confuses MSBuild paths
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var f in new[] { "CleanShop.csproj", "Shop.cs", "Program.cs" })
                File.Copy(Path.Combine(repo, "samples", "CleanShop", f), Path.Combine(dir, f));
            var csproj = Path.Combine(dir, "CleanShop.csproj");
            File.WriteAllText(csproj, File.ReadAllText(csproj).Replace(@"..\..\src\", Path.Combine(repo, "src") + Path.DirectorySeparatorChar));
            File.WriteAllText(Path.Combine(dir, ".gitignore"), "bin/\nobj/\n*.db\n");
            Run(dir, "git", "init", "-q");
            Run(dir, "git", "add", "-A");
            Run(dir, "git", "-c", "user.email=t@t", "-c", "user.name=t", "commit", "-q", "-m", "clean app");

            Init.Run(dir, null);
            var (was, said) = (Console.Out, new StringWriter());
            Console.SetOut(said);
            try { Assert.Equal(0, await Init.SuggestAsync(dir)); }
            finally { Console.SetOut(was); }
            // The README's words, as the tool prints them: where the suggestions are, and that none of them is on.
            Assert.Contains($"Suggestions: {Path.Combine(dir, "vetoable.suggested.json")}. Nothing in it is on: your app reads only vetoable.json. Rename it to vetoable.json to keep them all, or copy only what you keep.", said.ToString());
            Assert.False(File.Exists(Path.Combine(dir, "vetoable.json")));

            var changed = Run(dir, "git", "status", "--porcelain").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[3..]).Order().ToList();
            // the csproj: VET010 as an error (ADR 0018 §8); the suggestions beside vetoable.json, which init never makes: nothing is on until kept
            Assert.Equal(["CleanShop.csproj", "Program.cs", "vetoable.suggested.json"], changed);
            Assert.Contains("<WarningsAsErrors>$(WarningsAsErrors);VET010</WarningsAsErrors>", File.ReadAllText(csproj));
            var diff = Run(dir, "git", "diff", "--numstat", "Program.cs");
            Assert.StartsWith("1\t0\tProgram.cs", diff);
            var json = VetoableJson.Load(Path.Combine(dir, "vetoable.suggested.json"))!;
            Assert.True(json.Entities["Customer"].Fields["Email"].Sensitive);
            Assert.True(json.Entities["Customer"].Fields["PasswordHash"].Hidden);

        }
        finally { DeleteTree(dir); }
    }

    /// <summary>Git marks its object files read-only, and Windows refuses to delete those: clear the mark first. Cleanup never fails the test.</summary>
    private static void DeleteTree(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
