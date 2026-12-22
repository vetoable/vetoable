using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace QuickStart;

// For the first ten minutes only: a sign-in for an app that has none yet, so you can try Vetoable with three people.
// The quick start does not register it; the README's "No sign-in yet?" step shows how.

// snippet: trial-sign-in
/// <summary>Development only: it does nothing in any other environment. Whoever names themselves (header X-Trial-User or the cookie set by /trial/{name}) is signed in as staff.</summary>
public sealed class TrialSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IWebHostEnvironment env)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!env.IsDevelopment()) return Task.FromResult(AuthenticateResult.NoResult());   // a copied handler does nothing elsewhere
        var name = Request.Headers["X-Trial-User"].FirstOrDefault() ?? Request.Cookies["trial-user"];
        if (string.IsNullOrEmpty(name)) return Task.FromResult(AuthenticateResult.NoResult());
        // "amr" is what a real sign-in carries (how the person proved who they are); Vetoable accepts only a person's sign-in.
        var identity = new ClaimsIdentity(
            [new Claim("sub", name), new Claim(ClaimTypes.Role, "staff"), new Claim("amr", "trial")], "trial", "sub", ClaimTypes.Role);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "trial")));
    }
}
// end snippet

public static class TrialSignInRegistration
{
    public static void Services(WebApplicationBuilder builder)
    {
        // snippet: trial-services
        builder.Services.AddAuthentication();   // always: app.UseAuthentication() needs it in every environment
        if (builder.Environment.IsDevelopment())   // the trial sign-in itself: never in production
            builder.Services.AddAuthentication("trial").AddScheme<AuthenticationSchemeOptions, TrialSignIn>("trial", null);
        // end snippet
    }

    public static void Pipeline(WebApplication app)
    {
        // snippet: trial-pipeline
        app.UseAuthentication();
        app.UseAuthorization();
        if (app.Environment.IsDevelopment())
            app.MapGet("/trial/{name}", (string name, HttpContext http) =>
            {
                http.Response.Cookies.Append("trial-user", name);   // then open /vetoable in the same browser
                return Results.Redirect("/vetoable");
            });
        // end snippet
    }
}
