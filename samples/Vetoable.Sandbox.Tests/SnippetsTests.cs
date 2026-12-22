using System.Diagnostics;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design task 10 (server part): the code panel's fragments are the real source, and a missing marker fails the build.</summary>
public sealed class SnippetsTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    [Fact]
    public async Task The_snippets_are_the_source_between_the_markers()
    {
        await using var host = new SandboxHost();
        var snippets = await SandboxHost.GetAsync(host.Visitor(), "/sandbox/snippets"); // no session needed
        Assert.Equal(["setup", "code", "rules", "masking", "policy"], snippets.EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        foreach (var s in snippets.EnumerateArray())
        {
            var lines = File.ReadAllLines(Path.Combine(RepoRoot(), s.GetProperty("path").GetString()!));
            var from = s.GetProperty("startLine").GetInt32();
            var to = s.GetProperty("endLine").GetInt32();
            Assert.Contains("// sandbox:begin " + s.GetProperty("name").GetString(), lines[from - 2]);
            Assert.Contains("// sandbox:end", lines[to]);
            var code = s.GetProperty("code").GetString()!.Split('\n');
            Assert.Equal(to - from + 1, code.Length);
            for (var i = 0; i < code.Length; i++) Assert.Equal(lines[from - 1 + i].Trim(), code[i].Trim());
        }
        var setup = snippets[0];
        var vetoableLine = setup.GetProperty("highlights").GetProperty("vetoable").GetInt32();
        Assert.Equal("services.AddVetoable<OpsContext>();", setup.GetProperty("code").GetString()!.Split('\n')[vetoableLine - 1]);
        var code0 = snippets[1];
        Assert.Contains("throw new BusinessRuleException", code0.GetProperty("code").GetString()!.Split('\n')[code0.GetProperty("highlights").GetProperty("refused").GetInt32() - 1]);
    }

    [Theory]
    [InlineData("// nothing here\n", "is missing")]
    [InlineData("// sandbox:begin demo\nvar x = 1;\n// sandbox:end\n", null)]
    [InlineData("// sandbox:begin demo\nvar x = 1;\n", "sandbox:end")]
    [InlineData("// sandbox:begin demo\nvar y = 2;\n// sandbox:end\n", "highlight 'h'")]
    public async Task A_missing_marker_or_anchor_fails_the_build(string source, string? error)
    {
        var dir = Directory.CreateTempSubdirectory("snippets-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "src.cs"), source);
            var targets = Path.Combine(RepoRoot(), "samples", "Vetoable.Sandbox", "Snippets", "Snippets.targets");
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "probe.proj"), $"""
                <Project>
                  <PropertyGroup><IntermediateOutputPath>obj/</IntermediateOutputPath><SandboxRepoRoot>$(MSBuildProjectDirectory)</SandboxRepoRoot></PropertyGroup>
                  <ItemGroup><SandboxSnippet Include="src.cs" Name="demo" Title="Demo" Highlights="h=var x" /></ItemGroup>
                  <Import Project="{targets}" />
                </Project>
                """);
            var run = Process.Start(new ProcessStartInfo(Environment.ProcessPath!.EndsWith("dotnet", StringComparison.Ordinal) || Environment.ProcessPath.EndsWith("dotnet.exe", StringComparison.Ordinal) ? Environment.ProcessPath : "dotnet",
                ["msbuild", "probe.proj", "-t:CutSandboxSnippets", "-nologo", "-v:q"]) { WorkingDirectory = dir.FullName, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = await run.StandardOutput.ReadToEndAsync() + await run.StandardError.ReadToEndAsync();
            await run.WaitForExitAsync();
            if (error is null)
            {
                Assert.True(run.ExitCode == 0, output);
                var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir.FullName, "obj", "snippets.json"))).RootElement;
                Assert.Equal("var x = 1;", json[0].GetProperty("code").GetString());
                Assert.Equal(1, json[0].GetProperty("highlights").GetProperty("h").GetInt32());
            }
            else
            {
                Assert.NotEqual(0, run.ExitCode);
                Assert.Contains(error, output);
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
