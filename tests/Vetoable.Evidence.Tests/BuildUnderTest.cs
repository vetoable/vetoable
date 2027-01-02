using System.Reflection;
using System.Runtime.Versioning;

namespace Vetoable.Evidence.Tests;

/// <summary>Which build of Vetoable.Evidence a test runs against, and the repository it came from.</summary>
public static class BuildUnderTest
{
    public static Assembly Assembly => typeof(DiffFingerprint).Assembly;

    public static string? TargetFramework => Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;

    public static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    public static string Resource(string name)
    {
        using var stream = typeof(BuildUnderTest).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"No resource {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public class BuildUnderTestTests
{
    /// <summary>Every other test here is about the netstandard2.0 build: if the reference ever resolved to net10.0, they would prove nothing.</summary>
    [Fact]
    public void The_tests_run_against_the_netstandard2_0_build() =>
        Assert.Equal(".NETStandard,Version=v2.0", BuildUnderTest.TargetFramework);

    /// <summary>
    /// The netstandard2.0 build has the public surface the net10.0 build has (tests/PublicSurface/Vetoable.Evidence.txt is taken from
    /// the net10.0 one): the same public types. Its polyfills are internal and add none.
    /// </summary>
    [Fact]
    public void The_netstandard2_0_build_has_the_same_public_types_as_the_list()
    {
        var listed = File.ReadAllLines(Path.Combine(BuildUnderTest.Repo(), "tests", "PublicSurface", "Vetoable.Evidence.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith(" ", StringComparison.Ordinal) && !l.StartsWith("internals-visible-to", StringComparison.Ordinal))
            .Select(l => l.Split(' ').First(w => w.StartsWith("Vetoable.", StringComparison.Ordinal)).Split('<', ':')[0])
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        var exported = BuildUnderTest.Assembly.GetExportedTypes().Select(t => t.FullName!.Replace('+', '.').Split('`')[0]).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(listed, exported);
    }
}
