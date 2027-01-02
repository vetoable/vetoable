using System.Reflection;
using System.Xml.Linq;

namespace Vetoable.Mcp.Tests;

/// <summary>
/// ADR 0031: a package that does not talk to a database does not depend on the EF Core adapter, so another adapter (EF6 is the
/// next) can be used with it. Checked in the project files (a reference nobody uses still becomes a dependency of the published
/// package), in the restored closure of each project (EF that arrives through somebody else's package) and in the built assemblies
/// (what the code really uses). The published packages are checked again by the pack job (.github/scripts/check-package-contents.py).
/// </summary>
public class NeutralPackagesTests
{
    private const string Adapter = "Vetoable.EntityFrameworkCore";

    /// <summary>Every project under src/ is on one of the two lists: a new package is put on one on purpose.</summary>
    private static readonly string[] Neutral = ["Vetoable.Evidence", "Vetoable.Abstractions", "Vetoable.Core", "Vetoable.Mcp", "Vetoable.Analyzers", "Vetoable.Cli"];

    /// <summary>The adapter itself, and the packages that still need it; ADR 0031 says what each one uses.</summary>
    private static readonly string[] NeedTheAdapter = [Adapter, "Vetoable.Agent", "Vetoable.AspNetCore", "Vetoable.Blazor"];

    /// <summary>
    /// Any EF package or assembly, whoever publishes it: Microsoft.EntityFrameworkCore.*, Npgsql.EntityFrameworkCore.PostgreSQL,
    /// Pomelo.EntityFrameworkCore.MySql, EntityFramework (EF6), and our own adapter.
    /// </summary>
    private static bool IsEntityFramework(string id) => id.Contains("EntityFramework", StringComparison.OrdinalIgnoreCase);

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    private static Dictionary<string, XDocument> Projects() => Directory.GetDirectories(Path.Combine(Repo(), "src"))
        .SelectMany(d => Directory.GetFiles(d, "*.csproj"))
        .ToDictionary(p => Path.GetFileNameWithoutExtension(p), XDocument.Load, StringComparer.Ordinal);

    /// <summary>The projects a project references, by name. A reference that only orders the build (the analyzer) is not a dependency.</summary>
    private static IEnumerable<string> References(XDocument project) => project.Descendants("ProjectReference")
        .Where(r => (string?)r.Attribute("ReferenceOutputAssembly") != "false")
        .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', '/')));

    private static HashSet<string> Closure(string project, Dictionary<string, XDocument> all)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var todo = new Stack<string>(References(all[project]));
        while (todo.TryPop(out var next))
            if (seen.Add(next))
                foreach (var further in References(all[next])) todo.Push(further);
        return seen;
    }

    [Fact]
    public void Every_project_under_src_is_either_neutral_or_named_as_needing_the_adapter()
    {
        Assert.Equal(Neutral.Concat(NeedTheAdapter).Order(StringComparer.Ordinal), Projects().Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void No_neutral_project_references_the_EF_Core_adapter_or_EF_Core_directly_or_through_another_project()
    {
        var all = Projects();
        foreach (var name in Neutral)
        {
            var reached = Closure(name, all);
            Assert.False(reached.Contains(Adapter), $"{name} reaches {Adapter} through its project references ({string.Join(", ", reached.Order())}). ADR 0031: move the type it needs to Vetoable.Core or Vetoable.Abstractions.");
            foreach (var project in reached.Append(name))
                Assert.DoesNotContain(all[project].Descendants("PackageReference").Select(p => (string)p.Attribute("Include")!), IsEntityFramework);
        }
    }

    /// <summary>
    /// The whole restored closure (obj/project.assets.json): an EF package that arrives through somebody else's package is found
    /// here, where the project files and the assembly's own references do not show it.
    /// </summary>
    [Theory]
    [InlineData("Vetoable.Evidence")]
    [InlineData("Vetoable.Abstractions")]
    [InlineData("Vetoable.Core")]
    [InlineData("Vetoable.Mcp")]
    [InlineData("Vetoable.Cli")]
    [InlineData("Vetoable.Analyzers")]
    public void Nothing_a_neutral_project_restores_is_an_EF_package_or_the_adapter(string project)
    {
        Assert.Contains(project, Neutral);
        var assets = Path.Combine(Repo(), "src", project, "obj", "project.assets.json");
        Assert.True(File.Exists(assets), $"{assets} is missing: restore the solution before the tests.");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(assets));
        var restored = doc.RootElement.GetProperty("libraries").EnumerateObject().Select(l => l.Name).ToList(); // "Id/Version", packages and projects
        Assert.DoesNotContain(restored, IsEntityFramework);
        if (project is "Vetoable.Core" or "Vetoable.Mcp") Assert.Contains(restored, l => l.StartsWith("Vetoable.Abstractions/", StringComparison.Ordinal)); // the file was really read
    }

    [Fact]
    public void Every_neutral_project_has_its_restored_closure_checked()
    {
        var checkedHere = typeof(NeutralPackagesTests).GetMethod(nameof(Nothing_a_neutral_project_restores_is_an_EF_package_or_the_adapter))!
            .GetCustomAttributesData().Where(a => a.AttributeType == typeof(InlineDataAttribute))
            .Select(a => (string)((IReadOnlyCollection<CustomAttributeTypedArgument>)a.ConstructorArguments[0].Value!).Single().Value!);
        Assert.Equal(Neutral.Order(StringComparer.Ordinal), checkedHere.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_packages_that_need_the_adapter_say_so_themselves()
    {
        // Got through another package, the dependency would vanish the day that package becomes neutral.
        var all = Projects();
        foreach (var name in new[] { "Vetoable.Agent", "Vetoable.AspNetCore" })
            Assert.Contains(Adapter, References(all[name]));
    }

    [Theory]
    [InlineData(typeof(Principal))]            // Vetoable.Evidence (ADR 0034)
    [InlineData(typeof(IVetoableClock))]       // Vetoable.Abstractions
    [InlineData(typeof(ChangeSetService))]     // Vetoable.Core
    [InlineData(typeof(VetoableToolset))]      // Vetoable.Mcp
    public void No_neutral_assembly_was_built_against_the_adapter_or_EF_Core(Type anyTypeOfIt)
    {
        var assembly = anyTypeOfIt.Assembly;
        Assert.Contains(assembly.GetName().Name, Neutral);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies().Select(a => a.Name!), IsEntityFramework);
    }

    /// <summary>The types that say nothing about a data store (ADR 0031 §2): in Vetoable.Core, in the namespace Vetoable. A move back would bring the reference back.</summary>
    [Theory]
    [InlineData(typeof(ActionRegistry))]
    [InlineData(typeof(VetoableJson))]
    [InlineData(typeof(VetoableDefaults))]
    [InlineData(typeof(DefaultVetoableAuthorizer))]
    [InlineData(typeof(VetoableAccessLists))]
    [InlineData(typeof(BuiltInActionNames))]
    [InlineData(typeof(VetoableHealth))]
    [InlineData(typeof(VetoableBackgroundOptions))]
    public void The_neutral_types_live_in_the_core_in_the_namespace_Vetoable(Type type)
    {
        Assert.Same(typeof(ChangeSetService).Assembly, type.Assembly);
        Assert.Equal("Vetoable", type.Namespace);
    }

    /// <summary>
    /// Delivery moved with them (ADR 0031 §2) and is not public: its name would clash with an app's own Delivery under
    /// <c>using Vetoable;</c>, and only the adapter and Vetoable.AspNetCore ask it.
    /// </summary>
    [Fact]
    public void Delivery_lives_in_the_core_and_is_not_public()
    {
        var type = typeof(ChangeSetService).Assembly.GetType("Vetoable.Delivery");
        Assert.NotNull(type);
        Assert.False(type.IsPublic);
    }

    [Fact]
    public void No_public_type_of_a_neutral_assembly_is_in_an_adapters_namespace()
    {
        foreach (var assembly in new[] { typeof(Principal).Assembly, typeof(IVetoableClock).Assembly, typeof(ChangeSetService).Assembly, typeof(VetoableToolset).Assembly })
            Assert.DoesNotContain(assembly.GetExportedTypes(), t => IsEntityFramework(t.Namespace ?? ""));
    }

    [Fact]
    public void VetoableDefaults_is_hidden_from_completion()
    {
        var hidden = typeof(VetoableDefaults).GetCustomAttribute<System.ComponentModel.EditorBrowsableAttribute>();
        Assert.Equal(System.ComponentModel.EditorBrowsableState.Never, hidden?.State);
    }
}
