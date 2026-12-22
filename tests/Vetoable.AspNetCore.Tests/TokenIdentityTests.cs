using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

public class TokenIdentityTests
{
    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "jwt"));

    /// <summary>
    /// The defect: without AddVetoableAuthorization nothing registered IHttpContextAccessor, and every tool call answered "The
    /// action failed." WithVetoableTools now registers what UseTokenIdentity needs.
    /// </summary>
    [Fact]
    public void UseTokenIdentity_registers_the_accessor_it_reads_the_request_through()
    {
        var services = new ServiceCollection();
        services.AddDbContext<Vetoable.EntityFrameworkCore.Tests.ShopDb>();
        services.AddVetoable<Vetoable.EntityFrameworkCore.Tests.ShopDb>();
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHttpContextAccessor));

        var mine = new HttpContextAccessor();
        var kept = new ServiceCollection().AddSingleton<IHttpContextAccessor>(mine);
        kept.AddDbContext<Vetoable.EntityFrameworkCore.Tests.ShopDb>();
        kept.AddVetoable<Vetoable.EntityFrameworkCore.Tests.ShopDb>();

        Vetoable.Mcp.VetoableMcpExtensions.WithVetoableTools(services.AddMcpServer(), o => o.UseTokenIdentity());
        Vetoable.Mcp.VetoableMcpExtensions.WithVetoableTools(kept.AddMcpServer(), o => o.UseTokenIdentity());

        Assert.Contains(services, d => d.ServiceType == typeof(IHttpContextAccessor));
        Assert.Same(mine, Assert.Single(kept, d => d.ServiceType == typeof(IHttpContextAccessor)).ImplementationInstance); // the app's own stays the only one
    }

    /// <summary>Options used without WithVetoableTools (a toolset made by hand): the first call names the line to add, not "No service for type".</summary>
    [Fact]
    public void Without_the_accessor_token_identity_says_which_line_to_add()
    {
        var options = new Vetoable.Mcp.VetoableToolOptions().UseTokenIdentity();
        var ex = Assert.Throws<InvalidOperationException>(() => options.ResolveSubject(new ServiceCollection().BuildServiceProvider()));
        Assert.Contains("builder.Services.AddHttpContextAccessor();", ex.Message);
    }

    [Fact]
    public void User_token_means_the_user_via_this_agent() =>
        Assert.Equal("jordan", TokenIdentity.ResolveSubject(User(("sub", "jordan"), ("scp", "vetoable")), "agent:a")!.Id);

    [Fact]
    public void Client_credentials_of_this_agent_means_the_agent_alone() =>
        Assert.Null(TokenIdentity.ResolveSubject(User(("sub", "agent:a"), ("client_id", "agent:a")), "agent:a"));

    [Theory]
    [InlineData("agent:a@clients", null, null, true)]         // Auth0 client credentials of this agent
    [InlineData("agent:b@clients", null, null, false)]        // Auth0, another machine
    [InlineData("0f3c-oid", "agent:a", "app", true)]           // Entra app-only token of this agent
    [InlineData("0f3c-oid", "agent:b", "app", false)]          // Entra app-only token of another app
    public void Machine_tokens_are_never_treated_as_a_person_B7(string sub, string? azp, string? idtyp, bool isThisAgent)
    {
        var claims = new List<(string, string)> { ("sub", sub), ("scp", "x") }; // even with a scope, machine signs win
        if (azp is not null) claims.Add(("azp", azp));
        if (idtyp is not null) claims.Add(("idtyp", idtyp));
        if (isThisAgent) Assert.Null(TokenIdentity.ResolveSubject(User(claims.ToArray()), "agent:a"));
        else Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(User(claims.ToArray()), "agent:a"));
    }

    [Fact]
    public void Person_token_with_an_authorized_party_is_still_a_person() =>
        Assert.Equal("jordan", TokenIdentity.ResolveSubject(User(("sub", "jordan"), ("azp", "spa-client"), ("scp", "read")), "agent:a")!.Id);

    [Theory]
    [InlineData("svc-uuid", "agent:b", "preferred_username", "service-account-agent-b")] // Keycloak client credentials
    [InlineData("0f3c-oid", "agent:b", "roles", "Orders.Write")]                      // Entra app-only token without idtyp
    public void Token_without_a_sign_of_a_signed_in_user_is_never_a_person_B7(string sub, string azp, string type, string value) =>
        Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(User(("sub", sub), ("azp", azp), (type, value)), "agent:a"));

    [Fact]
    public void Okta_client_credentials_token_is_a_machine_Z1()
    {
        // Okta: sub == cid, a scope, no azp/client_id. The cid makes it this agent, never a person.
        Assert.Null(TokenIdentity.ResolveSubject(User(("sub", "agent:a"), ("cid", "agent:a"), ("scp", "orders")), "agent:a"));
        Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(User(("sub", "0oa-other"), ("cid", "0oa-other"), ("scp", "orders")), "agent:a"));
    }

    [Fact]
    public void Host_can_replace_the_person_rule() =>
        Assert.Equal("jordan", TokenIdentity.ResolveSubject(User(("sub", "jordan")), "agent:a", isPerson: _ => true)!.Id);

    [Theory]
    [InlineData("""{"sub":"agent:a","act":{"sub":"agent:b"}}""", "chains")]
    [InlineData("""{"nosub":1}""", "no sub")]
    [InlineData("not json", "not valid JSON")]
    [InlineData("""{"sub":"agent:b"}""", "another agent")]
    public void Bad_act_claims_are_refused(string act, string reason)
    {
        var ex = Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(User(("sub", "jordan"), ("act", act)), "agent:a"));
        Assert.Contains(reason, ex.Message);
    }

    [Fact]
    public void Anonymous_is_refused() =>
        Assert.Throws<VetoableForbiddenException>(() => TokenIdentity.ResolveSubject(new ClaimsPrincipal(new ClaimsIdentity()), "agent:a"));

    [Fact]
    public async Task Default_directory_knows_only_the_user_of_the_current_request()
    {
        var http = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = User(("sub", "jordan")) } };
        var dir = new CurrentRequestUserDirectory(http);
        Assert.NotNull(await dir.FindAsync(Principal.Human("jordan"), default));
        Assert.Null(await dir.FindAsync(Principal.Human("priya"), default)); // unknown = denied, never "someone else's claims"
    }
}

public class AuthorizerTests
{
    [Fact]
    public async Task Nothing_defined_means_nobody_may()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();
        services.AddScoped<IVetoableUserDirectory, Users>(); // scoped, as hosts usually do (DbContext inside)
        services.AddSingleton<AspNetCoreAuthorizer>();
        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var auth = sp.GetRequiredService<AspNetCoreAuthorizer>();

        Assert.False(await auth.CanReadAsync(Principal.Human("priya"), "Order", default));
        Assert.False(await auth.CanProposeAsync(Principal.Human("jordan"), new ActionCall("refunds.issue", "s", "{}"), default));
        Assert.False(await auth.CanUseActionAsync(Principal.Human("jordan"), "refunds.issue", default));
    }

    [Fact]
    public async Task Scoped_user_directory_works_behind_the_singleton_authorizer_B10()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Read, p => p.RequireRole("support")));
        services.AddScoped<IVetoableUserDirectory, Users>();
        services.AddSingleton<AspNetCoreAuthorizer>();
        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var auth = sp.GetRequiredService<AspNetCoreAuthorizer>();

        Assert.True(await auth.CanReadAsync(Principal.Human("jordan"), "Order", default));
        Assert.False(await auth.CanReadAsync(Principal.Human("bob"), "Order", default));
    }

    [Fact]
    public async Task Unknown_user_gets_nothing_even_from_a_policy_that_only_wants_authentication()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Read, p => p.RequireAuthenticatedUser()));
        services.AddScoped<IVetoableUserDirectory, Users>();
        services.AddSingleton<AspNetCoreAuthorizer>();
        using var sp = services.BuildServiceProvider();
        Assert.False(await sp.GetRequiredService<AspNetCoreAuthorizer>().CanReadAsync(Principal.Human("ghost"), "Order", default));
    }
}
