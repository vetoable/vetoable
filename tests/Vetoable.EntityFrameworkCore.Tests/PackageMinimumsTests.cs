using System.Diagnostics;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0019 §3: our packages never raise a framework package the app pinned. eShop pinned Microsoft.EntityFrameworkCore.Relational
/// 10.0.15 with central package management and got NU1109 because Vetoable floated to 10.0.16. A consumer pinned to the
/// minimums in the README must restore without a downgrade (NU1109, NU1605) or a range warning (NU1608).
/// </summary>
public class PackageMinimumsTests
{
    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    /// <summary>
    /// A consumer of one of our projects whose framework packages are pinned centrally, transitive ones included, as in eShop: a
    /// floor above a pin is NU1109 there (a direct PackageReference would win silently and hide it).
    /// </summary>
    private static async Task<(int Code, string Output)> RestoreConsumer(string project, IReadOnlyDictionary<string, string> pins)
    {
        var dir = Directory.CreateTempSubdirectory("vetoable-consumer-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "Directory.Packages.props"), $"""
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                    <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>
                  </PropertyGroup>
                  <ItemGroup>
                {string.Join("\n", pins.Select(p => $"    <PackageVersion Include=\"{p.Key}\" Version=\"{p.Value}\" />"))}
                  </ItemGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "Consumer.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup>
                                    <ProjectReference Include="{Path.Combine(Repo(), "src", project, project + ".csproj")}" />
                  </ItemGroup>
                </Project>
                """);
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", "restore Consumer.csproj")
            {
                WorkingDirectory = dir.FullName, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            // Build servers that dotnet leaves behind keep our pipes open on Windows after it exits: do not start them, read
            // both pipes at once, and after the exit wait for the pipes only a moment.
            start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            start.Environment["UseSharedCompilation"] = "false";
            start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var read = Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(30));
            return (process.ExitCode, read ? stdout.Result + stderr.Result : "(output not read: a child process still holds the pipes)");
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_consumer_pinned_to_the_minimums_keeps_its_versions()
    {
        // The EF adapter alone: the framework's first 10.0 release is enough.
        var ef = await RestoreConsumer("Vetoable.EntityFrameworkCore", new Dictionary<string, string>
        {
            ["Microsoft.EntityFrameworkCore.Relational"] = "10.0.0",
            ["Microsoft.Extensions.Hosting.Abstractions"] = "10.0.0",
            ["Microsoft.Extensions.Logging.Abstractions"] = "10.0.0",
            ["Microsoft.Extensions.Options"] = "10.0.0",
            ["Microsoft.Extensions.Configuration.Abstractions"] = "10.0.0",
        });
        Assert.True(ef.Code == 0 && !Bad(ef.Output), ef.Output);

        // Everything (with MCP): EF at 10.0.0, Microsoft.Extensions.* at the MCP SDK's 10.0.14 - older than eShop's 10.0.15.
        var all = await RestoreConsumer("Vetoable.AspNetCore", new Dictionary<string, string>
        {
            ["Microsoft.EntityFrameworkCore.Relational"] = "10.0.0",
            ["Microsoft.Extensions.Hosting.Abstractions"] = "10.0.14",
            ["Microsoft.Extensions.Logging.Abstractions"] = "10.0.14",
            ["Microsoft.Extensions.Options"] = "10.0.14",
            ["Microsoft.Extensions.Configuration.Abstractions"] = "10.0.14",
        });
        Assert.True(all.Code == 0 && !Bad(all.Output), all.Output);
    }

    private static bool Bad(string output) => output.Contains("NU1109") || output.Contains("NU1605") || output.Contains("NU1608");
}
