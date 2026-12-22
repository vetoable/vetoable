using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace NorthwindOps.Tests;

/// <summary>Sprint 4 recheck: the approvals page's ?as= sign-in (DemoAuthState) is the demo sign-in too.</summary>
public sealed class S4RecheckDemoTests
{
    [Fact]
    public async Task Holds_the_approvals_page_as_parameter_is_refused_outside_Development()
    {
        var db = $"Data Source=file:s4r{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keep = new SqliteConnection(db);
        keep.Open();
        await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:ops", db).UseEnvironment("Production"));
        app.CreateClient().Dispose();
        using var scope = app.Services.CreateScope();
        var nav = scope.ServiceProvider.GetRequiredService<NavigationManager>();
        typeof(NavigationManager).GetMethod("Initialize", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string), typeof(string)])!
            .Invoke(nav, ["http://localhost/", "http://localhost/approvals?as=nora"]);
        var state = await scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
        Assert.False(state.User.Identity?.IsAuthenticated == true, $"Production signed in '{state.User.FindFirst("sub")?.Value}' from ?as=");
    }
}
