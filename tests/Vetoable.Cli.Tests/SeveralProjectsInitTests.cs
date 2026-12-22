using System.Text;

namespace Vetoable.Cli.Tests;

/// <summary>
/// An app of several projects (Clean Architecture): the web project starts the app, another project registers the DbContext.
/// init follows the project references, runs the web project, and leaves the file's encoding alone.
/// </summary>
public class SeveralProjectsInitTests : IDisposable
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "multi-" + Guid.NewGuid().ToString("N")[..8]);
    private string Web => Path.Combine(_root, "src", "Web");
    private string Infra => Path.Combine(_root, "src", "Infrastructure");
    private string Registration => Path.Combine(Infra, "DependencyInjection.cs");

    public SeveralProjectsInitTests()
    {
        Directory.CreateDirectory(Web);
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution />\n");
        Directory.CreateDirectory(Path.Combine(Infra, "obj"));
        File.WriteAllText(Path.Combine(Web, "Web.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup><ProjectReference Include=\"..\\Infrastructure\\Infrastructure.csproj\" /></ItemGroup>\n</Project>\n");
        File.WriteAllText(Path.Combine(Web, "Program.cs"), "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddInfrastructureServices();\n");
        File.WriteAllText(Path.Combine(Infra, "Infrastructure.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        File.WriteAllText(Registration, "builder.Services.AddDbContext<AppDb>(o => o.UseNpgsql(cs));\nbuilder.EnrichNpgsqlDbContext<AppDb>();\n", new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(Infra, "obj", "Generated.cs"), "s.AddDbContext<Other>(x);\n");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void From_the_web_project_init_finds_the_DbContext_in_a_project_it_references()
    {
        var result = Init.Run(Web, null);
        Assert.Equal(Registration, Directory.GetFiles(Infra, "*.cs").Single());
        Assert.Contains("builder.Services.AddVetoable<AppDb>();", File.ReadAllText(Registration));
        Assert.Contains("DependencyInjection.cs", result.Message);
        Assert.DoesNotContain("AddVetoable", File.ReadAllText(Path.Combine(Infra, "obj", "Generated.cs")));
        Assert.Contains("Infrastructure.csproj: VET010", result.Message); // the project that holds the registration, which gets the analyzer
    }

    [Fact]
    public void From_the_solution_folder_init_finds_the_one_web_project_and_runs_it()
    {
        Init.Run(_root, null);
        Assert.Contains("AddVetoable<AppDb>", File.ReadAllText(Registration));
        Assert.Equal(Web, Init.HostDir(_root));
        Assert.Equal(Web, Init.HostDir(Web));
    }

    [Fact]
    public void The_file_keeps_its_byte_order_mark_and_changes_by_one_line()
    {
        var before = File.ReadAllBytes(Registration);
        Init.Run(_root, null);
        var after = File.ReadAllBytes(Registration);
        Assert.True(after.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal(1, Encoding.UTF8.GetString(after).Split('\n').Length - Encoding.UTF8.GetString(before).Split('\n').Length);
    }

    [Fact]
    public void A_file_without_a_byte_order_mark_stays_without_one()
    {
        File.WriteAllText(Registration, "builder.Services.AddDbContext<AppDb>(o => o.UseNpgsql(cs));\n", new UTF8Encoding(false));
        Init.Run(Web, null);
        Assert.False(File.ReadAllBytes(Registration).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
    }

    [Fact]
    public void Two_web_projects_in_the_folder_are_not_guessed()
    {
        var admin = Path.Combine(_root, "src", "Admin");
        Directory.CreateDirectory(admin);
        File.WriteAllText(Path.Combine(admin, "Admin.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n");
        var ex = Assert.Throws<InvalidOperationException>(() => Init.Run(_root, null));
        Assert.Contains("pass --project", ex.Message);
        Assert.Contains("Admin.csproj", ex.Message);
        Assert.Contains("Web.csproj", ex.Message);
    }

    [Fact]
    public void No_registration_in_the_referenced_projects_says_where_it_looked()
    {
        File.WriteAllText(Registration, "// nothing here\n");
        var ex = Assert.Throws<InvalidOperationException>(() => Init.Run(Web, null));
        Assert.Contains("or the projects it references", ex.Message);
    }

    [Fact]
    public void A_project_reference_that_leaves_the_app_is_not_the_app()
    {
        // A shared library next to the app (outside its solution folder) registers a DbContext of its own: init never edits it.
        var app = Path.Combine(_root, "app");
        var shared = Path.Combine(_root, "shared");
        Directory.CreateDirectory(Path.Combine(app, "src", "Web"));
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(app, "App.slnx"), "<Solution />\n");
        File.WriteAllText(Path.Combine(app, "src", "Web", "Web.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup><ProjectReference Include=\"..\\..\\..\\shared\\Shared.csproj\" /></ItemGroup>\n</Project>\n");
        File.WriteAllText(Path.Combine(app, "src", "Web", "Program.cs"), "services.AddDbContext<WebDb>(o => o.UseSqlite(cs));\n");
        File.WriteAllText(Path.Combine(shared, "Shared.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n</Project>\n");
        File.WriteAllText(Path.Combine(shared, "Library.cs"), "services.AddDbContext<LibraryDb>(o => o.UseSqlite(cs));\n");

        Init.Run(Path.Combine(app, "src", "Web"), null);

        Assert.Contains("AddVetoable<WebDb>", File.ReadAllText(Path.Combine(app, "src", "Web", "Program.cs")));
        Assert.DoesNotContain("AddVetoable", File.ReadAllText(Path.Combine(shared, "Library.cs")));
    }
}
