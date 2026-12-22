extern alias package;

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;
using Vetoable.EntityFrameworkCore;

namespace Examples.Tests;

/// <summary>
/// docs/extending.md: the Lessons package of samples/Examples/Package, written with the extension points the page lists. Neither
/// the sample nor this project sees an internal of Vetoable, so what compiles and passes here is what a package of anyone's can
/// do. The first test runs the page's own commands; the others prove what the page says and a command cannot show.
/// </summary>
public class PackageExampleTests
{
    private const string Page = "docs/extending.md";

    [Fact]
    public async Task A_package_brings_a_right_a_table_an_action_an_endpoint_an_audit_entry_and_text_for_the_assistant()
    {
        await using var app = new ExampleApp<package::Program>();
        string? lesson = null;
        var answers = await DocScript.RunAsync(Page, app.CreateClient(), (command, answer) =>
        {
            if (command == 5) lesson = JsonDocument.Parse(answer).RootElement.GetProperty("id").GetString(); // Marcus's suggestion of the lesson
            // "the field the action fills from VetoableExecutionContext.ChangeSetId": after the apply it holds this suggestion's id.
            if (command == 8) Assert.Contains($"\"field\":\"MadeUnder\",\"before\":null,\"after\":\"{lesson}\"", answer);
            return Task.CompletedTask;
        });
        Assert.Equal(22, answers.Count);

        // "served by the core from the package's assembly": the path /meta gives is the embedded lessons.js, which defines both elements.
        var http = app.CreateClient();
        var script = Regex.Match(answers[0], "\"script\":\"(?<path>/vetoable/ui/ext/lessons/[0-9a-f]+/module\\.js)\"");
        Assert.True(script.Success, answers[0]);
        var module = await http.GetStringAsync(script.Groups["path"].Value);
        Assert.Equal(DocScript.Read("samples/Examples/Package/lessons.js"), module.ReplaceLineEndings("\n"));
        Assert.Contains("customElements.define('lessons-page'", module);
        Assert.Contains("customElements.define('lessons-used'", module);

        // The numbers the page shows in /meta are the running core's.
        Assert.Contains($"\"seam\":{VetoableSeam.Breaking},\"seamLevel\":{VetoableSeam.Additive},", answers[0]);
    }

    /// <summary>"A database stamped 1 gets the column that version 2 added": the step of the page's schema snippet, run by a real start.</summary>
    [Fact]
    public async Task A_database_stamped_with_version_1_of_the_package_gets_the_steps_column_at_the_next_start()
    {
        var database = ExampleApp<package::Program>.NewDatabase();
        await using var keep = new SqliteConnection(database);
        keep.Open();
        object? Scalar(string sql) { using var c = keep.CreateCommand(); c.CommandText = sql; return c.ExecuteScalar(); }
        const string HasTag = "SELECT COUNT(*) FROM pragma_table_info('lessons_Lessons') WHERE name = 'Tag'";
        const string Stamp = "SELECT Version FROM Packages WHERE Id = 'lessons'";

        await using (var fresh = new ExampleApp<package::Program>(database))
        {
            fresh.CreateClient(); // starts the host: a fresh package gets its tables and its stamp
            Assert.Equal((1L, 2L), (Scalar(HasTag), Scalar(Stamp)));
        }

        // The database as version 1 of the package left it: no Tag column, stamp 1.
        Scalar("ALTER TABLE lessons_Lessons DROP COLUMN Tag");
        Scalar("UPDATE Packages SET Version = 1 WHERE Id = 'lessons'");
        Assert.Equal((0L, 1L), (Scalar(HasTag), Scalar(Stamp)));

        await using var upgraded = new ExampleApp<package::Program>(database);
        var http = upgraded.CreateClient();
        Assert.Equal((1L, 2L), (Scalar(HasTag), Scalar(Stamp)));

        // And the package works on it: its endpoint reads the table through the model that has the column.
        http.DefaultRequestHeaders.Add("X-Trial-User", "marcus");
        Assert.Equal("[]", await http.GetStringAsync("/vetoable/lessons/list"));
    }

    /// <summary>"It is written against the public API only (the sample sees no internals of Vetoable)": no project of the product opens its internals to the sample or to these tests.</summary>
    [Fact]
    public void No_project_of_the_product_shows_its_internals_to_the_examples_or_their_tests()
    {
        var projects = Directory.EnumerateFiles(Path.Combine(DocScript.Root, "src"), "*.csproj", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(projects);
        string[] examples = [.. Directory.GetDirectories(Path.Combine(DocScript.Root, "samples/Examples")).Select(d => Path.GetFileName(d)!), "Examples.Tests"];
        foreach (var project in projects)
            foreach (Match friend in Regex.Matches(File.ReadAllText(project), "InternalsVisibleTo Include=\"(?<name>[^\"]+)\""))
                Assert.DoesNotContain(friend.Groups["name"].Value, examples);
    }

    /// <summary>"when they do not fit, the app stops at startup with a plain message".</summary>
    [Fact]
    public void Require_passes_for_the_running_core_and_stops_a_package_built_for_another_with_plain_words()
    {
        VetoableSeam.Require("lessons", VetoableSeam.Breaking, VetoableSeam.Additive);
        VetoableSeam.Require("lessons", VetoableSeam.Breaking); // an older level is served

        var newer = Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("lessons", VetoableSeam.Breaking + 1));
        Assert.Equal($"Package 'lessons' was built for extension version {VetoableSeam.Breaking + 1}, but this Vetoable core has {VetoableSeam.Breaking}. Update Vetoable. Nothing was changed.", newer.Message);
        var older = Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("lessons", VetoableSeam.Breaking - 1));
        Assert.Contains("Update the package.", older.Message);
        var level = Assert.Throws<InvalidOperationException>(() => VetoableSeam.Require("lessons", VetoableSeam.Breaking, VetoableSeam.Additive + 1));
        Assert.Equal($"Package 'lessons' needs extension level {VetoableSeam.Additive + 1}, but this Vetoable core has {VetoableSeam.Additive}. Update Vetoable. Nothing was changed.", level.Message);

        // The registration of the page asks for the numbers the page's /meta answer shows.
        Assert.Contains($"VetoableSeam.Require(\"lessons\", breaking: {VetoableSeam.Breaking}, additive: {VetoableSeam.Additive});", DocScript.Read(Page));
    }

    /// <summary>"A package id may not be one of the core's route names (...)": every name the page lists there.</summary>
    [Fact]
    public void Every_id_the_page_calls_reserved_is_refused_as_a_package_id()
    {
        var sentence = Regex.Match(DocScript.Read(Page), @"A package id may not be one of the core's route names \((?<names>[^)]+)\)");
        Assert.True(sentence.Success, "the sentence about reserved ids is gone from the page");
        var names = Regex.Matches(sentence.Groups["names"].Value, "`(?<name>[a-z-]+)`").Select(m => m.Groups["name"].Value).ToList();
        Assert.True(names.Count >= 9, string.Join(", ", names));
        foreach (var name in names)
        {
            Assert.Contains(name, VetoablePackageRules.ReservedIds);
            Assert.False(VetoablePackageRules.IsValidId(name), name);
        }
        Assert.True(VetoablePackageRules.IsValidId("lessons"));
    }

    /// <summary>
    /// "A host can say the same on the builder ...; saying both is one action, not a clash", and "IActionCatalog.List() returns
    /// ActionListing ... for every registered action".
    /// </summary>
    [Fact]
    public void Saying_the_action_on_the_builder_and_in_the_package_is_one_action_and_the_catalog_lists_it_as_the_packages()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<package::ShopContext>(o => o.UseSqlite("Data Source=:memory:"));
        services.AddScoped<package::StockService>();
        services.AddVetoable<package::ShopContext>(v => v.AddActions<package::StockService>().AddPackageActions<package::LessonActions>("lessons"));
        package::LessonsRegistration.AddLessons(services);
        using var provider = services.BuildServiceProvider();

        var listed = provider.GetRequiredService<IActionCatalog>().List();
        var add = Assert.Single(listed, a => a.Name == "lessons.add");
        Assert.Equal(("Add a lesson", "lessons"), (add.Label, add.PackageId));
        var stock = Assert.Single(listed, a => a.Name == "stock.add");
        Assert.Null(stock.PackageId);
    }
}
