using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace NorthwindOps.Tests;

// Sprint 4 retro: a red Holds_ is a hole. The demo is a template (dotnet new vetoable-demo): what it does, people copy.
public sealed class S4DemoBreakTests
{
    private static (WebApplicationFactory<Program> App, SqliteConnection Keep) Start(string environment)
    {
        var db = $"Data Source=file:s4{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keep = new SqliteConnection(db);
        keep.Open();
        var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:ops", db).UseEnvironment(environment));
        return (app, keep);
    }

    [Fact]
    public async Task Holds_the_demo_sign_in_header_is_refused_outside_Development()
    {
        var (app, keep) = Start("Production");
        await using var _ = app; await using var __ = keep;
        Exception? startup = null;
        HttpResponseMessage? res = null;
        try
        {
            var http = app.CreateClient();
            http.DefaultRequestHeaders.Add("X-Demo-User", "nora"); // anyone may claim to be an approver
            res = await http.GetAsync("/vetoable/changesets");
        }
        catch (Exception ex) { startup = ex; }
        Assert.True(startup is not null || res!.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
            $"Production accepted X-Demo-User: nora -> {(int?)res?.StatusCode}");
    }

    [Fact]
    public async Task Holds_a_persons_chat_is_not_readable_by_someone_else()
    {
        var (app, keep) = Start("Development");
        await using var _ = app; await using var __ = keep;
        var priya = app.CreateClient();
        priya.DefaultRequestHeaders.Add("X-Demo-User", "priya");
        (await priya.PostAsJsonAsync("/chat", new { text = "refund 50 for order 10250, Mrs Labrune is upset" })).EnsureSuccessStatusCode();
        var stranger = await app.CreateClient().GetAsync("/chat/priya/messages"); // nobody signed in
        var body = await stranger.Content.ReadAsStringAsync();
        Assert.True(stranger.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            $"{(int)stranger.StatusCode}: {body}");
    }

    /// <summary>VETOABLE_INIT left in a production environment: the app writes a file and stops itself after every start.</summary>
    [Fact]
    public async Task Holds_a_stray_VETOABLE_INIT_does_not_stop_a_production_app()
    {
        var path = Path.Combine(Path.GetTempPath(), $"s4-init-{Guid.NewGuid():N}.json");
        Environment.SetEnvironmentVariable("VETOABLE_INIT", path);
        try
        {
            var (app, keep) = Start("Production");
            await using var _ = app; await using var __ = keep;
            app.CreateClient().Dispose();
            var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
            await Task.Delay(500);
            Assert.False(File.Exists(path), "the production app wrote " + path);
            Assert.False(lifetime.ApplicationStopping.IsCancellationRequested, "the production app stopped itself");
        }
        finally { Environment.SetEnvironmentVariable("VETOABLE_INIT", null); File.Delete(path); }
    }
}
