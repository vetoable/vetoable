using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using QuickStart;

namespace Vetoable.AspNetCore.Tests;

public partial class DocsTests
{
    /// <summary>The trial sign-in handler itself refuses outside Development, so a copy of it does nothing in production.</summary>
    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    public async Task The_trial_sign_in_handler_signs_in_only_in_Development(string environment, bool signedIn)
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        b.WebHost.UseTestServer();
        // registered without the Development check on purpose: the handler must refuse by itself
        b.Services.AddAuthentication("trial").AddScheme<AuthenticationSchemeOptions, TrialSignIn>("trial", null);
        b.Services.AddAuthorization();
        await using var app = b.Build();
        app.UseAuthentication();
        app.MapGet("/who", (HttpContext http) => http.User.Identity?.IsAuthenticated == true ? $"{http.User.FindFirst("sub")?.Value}" : "nobody");
        await app.StartAsync();

        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Trial-User", "priya");
        var body = await client.GetStringAsync("/who");

        Assert.Equal(signedIn ? "priya" : "nobody", body);
    }

    /// <summary>Each code row quoted in the README table is code from samples/QuickStart/Row*.cs, which builds with only the usings the row names.</summary>
    [Theory]
    [InlineData("assistant", "samples/QuickStart/RowAssistant.cs", new[] { "using Vetoable.Agent;", "using Microsoft.Extensions.AI;" })]
    [InlineData("background", "samples/QuickStart/RowBackground.cs", new[] { "using Vetoable.EntityFrameworkCore;" })]
    public void The_code_rows_in_the_README_are_code_that_builds(string row, string path, string[] usings)
    {
        var lines = Read(path).Split('\n').ToList();
        var start = lines.FindIndex(l => l.Trim() == $"// row: {row}");
        Assert.True(start >= 0, $"{path}: no '// row: {row}'");
        var code = lines[start + 1].Trim();
        var readme = Read("README.md");
        var rowText = readme.Split('\n').SingleOrDefault(l => l.StartsWith('|') && l.Contains($"`{code}`"));
        Assert.True(rowText is not null, $"README.md: no table row quotes `{code}`");
        foreach (var u in usings) Assert.Contains($"`{u}`", rowText);
        // the sample file has exactly the usings the row names
        var sampleUsings = lines.Where(l => l.StartsWith("using ")).ToList();
        Assert.Equal(usings.Order(StringComparer.Ordinal), sampleUsings.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_README_keeps_the_trial_sign_in_warning_and_the_positioning_lines()
    {
        var readme = Read("README.md");
        Assert.Contains("lets anyone sign in as anyone, an approver included", Regex.Replace(readme, @"\s+", " "));
        Assert.Equal(1, Regex.Matches(readme, Regex.Escape("A gateway decides which tool an agent may call; Vetoable decides which data changes become real.")).Count);
        Assert.Contains("## Free core and Pro", readme);
    }
}
