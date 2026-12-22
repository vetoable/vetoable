using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// An exception of the app or its framework (ABP's EntityNotFoundException, a domain exception) thrown inside an action comes out of
/// the API as a plain problem answer, in Development too: no stack trace, no message of the exception, no internal name.
/// </summary>
public class FrameworkExceptionTests
{
    private static WebShop Shop(string environment) => new(configure: b => b.Environment.EnvironmentName = environment);

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task A_framework_exception_in_an_action_is_a_plain_problem_without_details(string environment)
    {
        await using var shop = Shop(environment);
        using var res = await shop.Http(shop.Token("jordan")).PostAsJsonAsync("/vetoable/changesets", new { action = "parcels.explode", arguments = new { id = 7 } });
        var raw = await res.Content.ReadAsStringAsync();
        Assert.Equal(422, (int)res.StatusCode); // the action could not run: the same status as Vetoable's own refusals
        Assert.DoesNotContain("hunter2", raw);
        Assert.DoesNotContain("db.internal", raw);
        Assert.DoesNotContain("FrameworkBusinessException", raw);
        Assert.DoesNotContain(" at Vetoable", raw);
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal("refused", doc.RootElement.GetProperty("code").GetString());
        Assert.Contains("details in the log", doc.RootElement.GetProperty("detail").GetString());
    }

    /// <summary>A store that fails the way a database does, with text that must never reach the caller.</summary>
    private class Failing : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? m, object?[]? args) =>
            throw new InvalidOperationException("Npgsql: password authentication failed for user \"vetoable\" at db.internal:5432");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task A_failure_that_is_not_an_action_stays_a_500_with_a_plain_message(string environment)
    {
        await using var shop = new WebShop(configure: b =>
        {
            b.Environment.EnvironmentName = environment;
            b.Services.AddSingleton(System.Reflection.DispatchProxy.Create<Vetoable.IChangeSetStore, Failing>());
        });
        using var res = await shop.Http(shop.Token("priya")).GetAsync("/vetoable/changesets");
        var raw = await res.Content.ReadAsStringAsync();
        Assert.Equal(500, (int)res.StatusCode);
        Assert.DoesNotContain("password", raw);
        Assert.DoesNotContain("db.internal", raw);
        Assert.DoesNotContain("InvalidOperationException", raw);
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal("failed", doc.RootElement.GetProperty("code").GetString());
        Assert.Contains("details are in the application's log", doc.RootElement.GetProperty("detail").GetString());
    }
}
