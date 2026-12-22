using Microsoft.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Cli.Tests;

// Sprint 4 retro: a red Holds_ is a hole.
public class S4CliBreakTests
{
    /// <summary>A Program.cs that picks the database per build: the line must reach every build, or init must refuse.</summary>
    [Fact]
    public void Holds_init_puts_the_line_where_every_build_gets_it()
    {
        const string program = """
            var builder = WebApplication.CreateBuilder(args);
            #if DEBUG
            builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite("Data Source=shop.db"));
            #else
            builder.Services.AddDbContext<ShopContext>(o => o.UseSqlServer(cs));
            #endif
            var app = builder.Build();
            """;
        string patched;
        try { patched = ProgramPatcher.Patch(program).Text; }
        catch (InvalidOperationException) { return; } // refusing with a reason is fine
        var release = patched[patched.IndexOf("#else", StringComparison.Ordinal)..];
        var after = patched[(patched.IndexOf("#endif", StringComparison.Ordinal))..];
        Assert.True(release.Contains("AddVetoable<ShopContext>") || after.Contains("AddVetoable<ShopContext>"),
            "the Release build gets no Vetoable:\n" + patched);
    }

    /// <summary>A quote inside a char literal ('"') is not the start of a string.</summary>
    [Fact]
    public void Holds_a_quote_in_a_char_literal_does_not_move_the_line()
    {
        const string program = """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(cs.Trim('"')));
            var app = builder.Build();
            app.MapGet("/orders", (ShopContext db) => db.Orders.ToListAsync());
            app.Run();
            """;
        string text;
        try { text = ProgramPatcher.Patch(program).Text; }
        catch (InvalidOperationException ex) { Assert.Fail("refused a valid Program.cs: " + ex.Message); return; }
        var lines = text.Split('\n');
        Assert.Equal("builder.Services.AddVetoable<ShopContext>();", lines[2].Trim());
    }

    /// <summary>"AddVetoable&lt;" in a comment (a TODO) is not the line.</summary>
    [Fact]
    public void Holds_a_comment_that_mentions_AddVetoable_is_not_the_line()
    {
        const string program = "// TODO: builder.Services.AddVetoable<ShopContext>(); after the demo\nbuilder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(cs));\n";
        Assert.True(ProgramPatcher.Patch(program).Changed);
    }

    private sealed class Person { public int Id { get; set; } public string Email { get; set; } = ""; }
    private sealed class Db(DbContextOptions<Db> o) : DbContext(o) { public DbSet<Person> People => Set<Person>(); }

    /// <summary>init never rewrites vetoable.json: what a person wrote there - comments included - stays.</summary>
    [Fact]
    public void Holds_init_keeps_a_persons_comments_in_vetoable_json()
    {
        const string existing = """
            {
              // Legal (Jordan, 2026-11): customer emails are public business contacts, do not mark them sensitive.
              "entities": { "Person": { "description": "A customer contact" } }
            }
            """;
        // Sprint 4 fix: a file with a person's comments is never rewritten; suggestions go next to it.
        var dir = Path.Combine(AppContext.BaseDirectory, "s413-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "vetoable.json");
        File.WriteAllText(path, existing);
        Assert.Equal(Path.Combine(dir, "vetoable.suggested.json"), VetoableInit.TargetFor(path));
        File.WriteAllText(path, "{ \"entities\": {} }");
        Assert.Equal(Path.Combine(dir, "vetoable.suggested.json"), VetoableInit.TargetFor(path)); // no comments: next to it all the same (nothing is on until kept)
        Directory.Delete(dir, true);
    }
}
