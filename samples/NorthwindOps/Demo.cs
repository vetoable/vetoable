using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;
using Vetoable;

namespace NorthwindOps;

/// <summary>
/// DEMO ONLY: "sign in" by naming yourself in the X-Demo-User header (API) or ?as= (approvals page). A real app uses its own
/// sign-in; Vetoable reads the person from the ClaimsPrincipal either way.
/// </summary>
public sealed class DemoSignIn(IOptionsMonitor<AuthenticationSchemeOptions> o, Microsoft.Extensions.Logging.ILoggerFactory l, UrlEncoder e,
    Microsoft.Extensions.Hosting.IHostEnvironment env)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
{
    public const string Scheme = "demo";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment(env)) return Task.FromResult(AuthenticateResult.NoResult()); // never outside Development
        var user = Request.Headers["X-Demo-User"].ToString();
        if (user.Length == 0) user = Request.Query["as"].ToString();
        return Task.FromResult(user.Length == 0 ? AuthenticateResult.NoResult() : AuthenticateResult.Success(new AuthenticationTicket(Person(user), Scheme)));
    }

    public static ClaimsPrincipal Person(string user) =>
        new(new ClaimsIdentity([new Claim("sub", user), new Claim("scp", "demo")], Scheme, "sub", "role"));
}

/// <summary>The approvals page knows who looks from ?as= (demo only).</summary>
public sealed class DemoAuthState(NavigationManager nav, Microsoft.Extensions.Hosting.IHostEnvironment env) : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (!Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment(env)) // never outside Development (recheck R2)
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal()));
        var query = new Uri(nav.Uri).Query.TrimStart('?').Split('&').Select(p => p.Split('=')).Where(p => p.Length == 2 && p[0] == "as").Select(p => p[1]).FirstOrDefault();
        return Task.FromResult(new AuthenticationState(query is null ? new ClaimsPrincipal() : DemoSignIn.Person(Uri.UnescapeDataString(query))));
    }
}

/// <summary>Delivers the planned emails by writing them to the log (a real app sends them).</summary>
public sealed class LogEmails(Microsoft.Extensions.Logging.ILogger<LogEmails> log, DemoFeed feed) : IVetoableEffectHandler
{
    public string Kind => "email";
    /// <summary>What was "sent" by this app (per instance: two apps in one process never see each other's emails).</summary>
    public List<string> Sent { get; } = new();
    public Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        lock (Sent) Sent.Add(message.Description);
        log.LogInformation("EMAIL {Description}", message.Description);
        feed.Add("email", "Email sent: " + message.Description, message.ChangeSetId == Guid.Empty ? null : message.ChangeSetId);
        return Task.CompletedTask;
    }
}
