using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>What <see cref="VetoableConsole.MapVetoableConsole"/> serves, and to whom (ADR 0016 §20).</summary>
public sealed class VetoableConsoleOptions
{
    /// <summary>The heading and the tab's title.</summary>
    public string Title { get; set; } = "Vetoable";

    /// <summary>A "Back to the app" link; none when null.</summary>
    public string? AppPath { get; set; }

    /// <summary>
    /// A viewer for auditors: the console shows no write button. A view, not a permission - what a person may do is decided
    /// by their rights; give read-only people no approval rights in the authorizer.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>The policy a person must meet to open it. Unset, the <c>vetoable:staff</c> policy if the host defines one.</summary>
    public string? Authorization { get; set; }

    /// <summary>The host's own rule instead of a policy; true opens it.</summary>
    public Func<HttpContext, bool>? AuthorizeWith { get; set; }

    /// <summary>
    /// Opens the page to anyone, signed in or not - the host's explicit choice, off by default, warned at startup. It opens
    /// the page, not the data: every window still reads through the API as the person, with their rights.
    /// </summary>
    public bool AllowAnonymous { get; set; }

    /// <summary>The host's stylesheets for the page (its font and colours); otherwise the system font.</summary>
    public IList<string> Stylesheets { get; } = new List<string>();

    /// <summary>The page's color-scheme: "light" (default), "dark", or "light dark" to follow the visitor's system.</summary>
    public string ColorScheme { get; set; } = "light";

    /// <summary>Where the host mapped <c>MapVetoable()</c>.</summary>
    public string ApiBase { get; set; } = "/vetoable";
}

/// <summary>
/// Endpoint metadata: what a console mapped at <see cref="Path"/> was told, so the settings page can show it (ADR 0030 §6). A copy of the
/// values taken at mapping, immutable: it holds neither the options object nor the host's rule, so nothing that reads an endpoint's
/// metadata can reach or change what the console decides with.
/// </summary>
internal sealed record VetoableConsoleMapping(string Path, string Title, bool ReadOnly, string? AppPath, string ColorScheme, string ApiBase, bool AllowAnonymous,
    string? Authorization, bool HasOwnRule)
{
    public static VetoableConsoleMapping Of(string path, VetoableConsoleOptions o) =>
        new(path, o.Title, o.ReadOnly, o.AppPath, o.ColorScheme, o.ApiBase, o.AllowAnonymous, o.Authorization, o.AuthorizeWith is not null);
}

/// <summary>
/// A ready-made Vetoable section inside the host's app (ADR 0016 §20): one line, <c>app.MapVetoableConsole()</c>, serves one
/// static page built from the windows. Until the host says who may open it (<see cref="VetoableConsoleOptions.Authorization"/>,
/// <see cref="VetoableConsoleOptions.AuthorizeWith"/>, or the <c>vetoable:staff</c> policy), it opens only for a developer on
/// their own machine (<see cref="IsDeveloperOnThisMachine"/>).
/// No inline script or style, the bundle by its integrity, a strict Content-Security-Policy, never cached.
/// </summary>
public static class VetoableConsole
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; font-src 'self'; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors 'self'; object-src 'none'";

    public static IEndpointConventionBuilder MapVetoableConsole(this IEndpointRouteBuilder app, string path = "/vetoable", Action<VetoableConsoleOptions>? configure = null)
    {
        var options = new VetoableConsoleOptions();
        configure?.Invoke(options);
        path = "/" + path.Trim('/');
        if (options.AllowAnonymous)
            app.ServiceProvider.GetService<VetoableHealth>()?.WarnOnce("vetoable:console-anonymous", AnonymousWarning(path));
        if (!Mapped(app, VetoableUi.DefaultPrefix + "/{hash}/" + VetoableUi.FileName)) app.MapVetoableUi();
        var endpoint = app.MapGet(path, (Delegate)((HttpContext http) => ServeAsync(http, options, path)));
        endpoint.AllowAnonymous(); // it decides itself: local only, the host's rule, or the policy (and challenges)
        endpoint.ExcludeFromDescription();
        endpoint.WithMetadata(VetoableConsoleMapping.Of(path, options)); // a copy of the values, for the settings page (ADR 0030 §6): never the options themselves
        return endpoint;
    }

    private static bool Mapped(IEndpointRouteBuilder app, string pattern) =>
        app.DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Any(e => string.Equals("/" + e.RoutePattern.RawText?.TrimStart('/'), pattern, StringComparison.Ordinal));

    private enum Verdict { Open, SignIn, NotAllowed, Unconfigured }

    private static async Task<Verdict> DecideAsync(HttpContext http, VetoableConsoleOptions o)
    {
        if (o.AllowAnonymous) return Verdict.Open;
        if (o.AuthorizeWith is { } rule) return rule(http) ? Verdict.Open : Verdict.NotAllowed;
        var sp = http.RequestServices;
        AuthorizationPolicy? policy = null;
        if (o.Authorization is { } name)
            policy = await sp.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(name)
                     ?? throw new InvalidOperationException($"MapVetoableConsole: no authorization policy named \"{name}\".");
        else policy = await VetoableStaff.PolicyAsync(sp);
        if (policy is null) return IsDeveloperOnThisMachine(http) ? Verdict.Open : Verdict.Unconfigured;
        if (http.User.Identity?.IsAuthenticated != true) return Verdict.SignIn;
        return (await sp.GetRequiredService<IAuthorizationService>().AuthorizeAsync(http.User, null, policy)).Succeeded ? Verdict.Open : Verdict.NotAllowed;
    }

    /// <summary>The warning at startup for <see cref="VetoableConsoleOptions.AllowAnonymous"/>.</summary>
    public static string AnonymousWarning(string path) =>
        $"The console at {path} is open to anyone (AllowAnonymous). That opens the page, not the data - every window reads through the API with the person's rights - " +
        "but anyone can see that it exists. Prefer options.Authorization or the vetoable:staff policy.";

    private static readonly string[] Forwarding = ["X-Forwarded-For", "Forwarded", "X-Real-IP", "X-Forwarded-Host"];

    /// <summary>
    /// The unconfigured fallback, for a developer on their own machine only: the Development environment, a request with no
    /// proxy's forwarding header, addressed to localhost, from a loopback address. Behind a same-host reverse proxy, a
    /// sidecar or a tunnel the request is loopback too - those carry forwarding headers or another Host, and are refused.
    /// </summary>
    public static bool IsDeveloperOnThisMachine(HttpContext http)
    {
        if (http.RequestServices.GetService<IHostEnvironment>()?.IsDevelopment() != true) return false;
        if (Forwarding.Any(h => http.Request.Headers.ContainsKey(h))) return false;
        var host = http.Request.Host.Host;
        if (!(string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || host is "127.0.0.1" or "[::1]" or "::1")) return false;
        var remote = http.Connection.RemoteIpAddress;
        return remote is null ? http.Connection.LocalIpAddress is null : IPAddress.IsLoopback(remote);
    }

    private static async Task<IResult> ServeAsync(HttpContext http, VetoableConsoleOptions o, string path)
    {
        var verdict = await DecideAsync(http, o);
        if (verdict == Verdict.SignIn && await CanChallengeAsync(http)) return Results.Challenge();
        Headers(http);
        // Nothing to challenge with (a new webapi has no sign-in; a development-only one is not there in production):
        // Results.Challenge() would throw and the page would answer 500. Say it instead (ADR 0016 §20).
        // An app that has schemes but names none to challenge with (two or more and no default) does have a sign-in: say which line is missing.
        if (verdict == Verdict.SignIn)
            return Results.Content(Refusal(o, "Sign in to open this.", await HasSchemesAsync(http)
                    ? "This app has a sign-in, but it does not say which one Vetoable can send you to: several authentication schemes are " +
                      "registered and none is the default for a challenge. Name one (AddAuthentication(\"<scheme>\"), or " +
                      "DefaultChallengeScheme in its options). Vetoable uses the app's own sign-in - see docs/who-can-do-what.md."
                    : "This app has no sign-in that Vetoable can send you to: no authentication scheme is registered " +
                      "(AddAuthentication), or it is one for Development only. Vetoable uses the app's own sign-in - see docs/who-can-do-what.md."),
                "text/html; charset=utf-8", Encoding.UTF8, StatusCodes.Status401Unauthorized);
        return verdict switch
        {
            Verdict.Open => Results.Content(Page(http, o), "text/html; charset=utf-8", Encoding.UTF8),
            Verdict.NotAllowed => Results.Content(Refusal(o, "This is only available to staff.", null), "text/html; charset=utf-8", Encoding.UTF8, StatusCodes.Status403Forbidden),
            _ => Results.Content(Refusal(o, $"Configure who can open {path}.",
                    "Until then it opens only for a developer on this machine (Development, http://localhost, no proxy). Set " +
                    "options.Authorization (a policy) or options.AuthorizeWith in MapVetoableConsole, or define the vetoable:staff " +
                    "policy - see docs/reference/windows.md."),
                "text/html; charset=utf-8", Encoding.UTF8, StatusCodes.Status403Forbidden),
        };
    }

    /// <summary>Whether the host has a scheme to challenge with; without one <c>Results.Challenge()</c> throws.</summary>
    private static async Task<bool> CanChallengeAsync(HttpContext http) =>
        http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes
        && http.RequestServices.GetService<IAuthenticationService>() is not null
        && await schemes.GetDefaultChallengeSchemeAsync() is not null;

    /// <summary>Whether the host registered any authentication scheme at all (the 401 page's two cases, ADR 0016 §20).</summary>
    private static async Task<bool> HasSchemesAsync(HttpContext http) =>
        http.RequestServices.GetService<IAuthenticationSchemeProvider>() is { } schemes && (await schemes.GetAllSchemesAsync()).Any();

    private static void Headers(HttpContext http)
    {
        var h = http.Response.Headers;
        h.ContentSecurityPolicy = ContentSecurityPolicy;
        h.XContentTypeOptions = "nosniff";
        h.CacheControl = "no-store";
        h["Referrer-Policy"] = "same-origin";
    }

    private static string Head(VetoableConsoleOptions o, string extra)
    {
        var e = HtmlEncoder.Default;
        var sheets = string.Concat(o.Stylesheets.Select(s => $"<link rel=\"stylesheet\" href=\"{e.Encode(s)}\">"));
        return "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
               "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
               $"<meta name=\"color-scheme\" content=\"{e.Encode(o.ColorScheme)}\"><title>{e.Encode(o.Title)}</title>{sheets}{extra}</head>";
    }

    private static string Page(HttpContext http, VetoableConsoleOptions o)
    {
        var e = HtmlEncoder.Default;
        var pathBase = http.Request.PathBase.Value ?? "";
        var attrs = new StringBuilder($" page heading=\"{e.Encode(o.Title)}\" base-url=\"{e.Encode(pathBase + o.ApiBase)}\"");
        if (o.AppPath is { } back) attrs.Append($" app-path=\"{e.Encode(back)}\"");
        if (o.ReadOnly) attrs.Append(" read-only");
        return Head(o, VetoableUi.ScriptTag(VetoableUi.DefaultPrefix, pathBase)) + $"<body><vetoable-console{attrs}></vetoable-console></body></html>";
    }

    private static string Refusal(VetoableConsoleOptions o, string said, string? how)
    {
        var e = HtmlEncoder.Default;
        return Head(o, "") + $"<body><main><h1>{e.Encode(said)}</h1>{(how is null ? "" : $"<p>{e.Encode(how)}</p>")}</main></body></html>";
    }
}
