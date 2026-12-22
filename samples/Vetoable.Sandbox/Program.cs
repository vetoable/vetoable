using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Vetoable;
using Vetoable.AspNetCore;
using Vetoable.Sandbox;
using Vetoable.Sandbox.Api;
using Vetoable.Sandbox.Cells;
using Vetoable.Sandbox.Identity;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("Sandbox").Get<SandboxOptions>() ?? new SandboxOptions();
// An image reused by accident must not hand out shops: the container sets Sandbox__Enabled=true on purpose.
if (!options.Enabled)
    throw new InvalidOperationException("Vetoable.Sandbox starts only with Sandbox:Enabled=true (environment: Sandbox__Enabled=true).");

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(options.Limits);
builder.Services.AddSingleton(TimeProvider.System);
// Keys in memory are fine for ONE replica: a restart ends every cell anyway. A second replica could not read this replica's
// cookies (nor find its cells): scaling out needs shared keys and session affinity (see the Dockerfile's notes).
builder.Services.AddDataProtection().SetApplicationName("Vetoable.Sandbox");
builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false); // no "Server: Kestrel"
builder.Services.AddSingleton<SandboxSession>();
builder.Services.AddSingleton<IVetoablePeople, SandboxPeople>(); // names in the windows (every cell falls back to the host)
builder.Services.AddSingleton<CellFactory>();
builder.Services.AddSingleton<CellRegistry>();
builder.Services.AddHostedService<CellSweeper>();
// The only sign-in: the sandbox's own. The dev sample's X-Demo-User is not referenced here, so it means nothing.
builder.Services.AddAuthentication(SandboxSignIn.Scheme).AddScheme<AuthenticationSchemeOptions, SandboxSignIn>(SandboxSignIn.Scheme, null);
// The staff gate (ADR 0016 §9): Vetoable's windows and endpoints are for the shop's people - Priya, Nora, Marcus - never for
// its customers. A shop visitor has no person sign-in, so no SandboxSignIn.StaffClaim.
builder.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireClaim(SandboxSignIn.StaffClaim, "true")));
builder.Services.AddProblemDetails();
builder.Services.AddSandboxLimits(options.Limits);
if (options.TrustForwardedFor)
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear(); // the ACA ingress is the only way in
        o.KnownProxies.Clear();
    });

var app = builder.Build();
if (options.TrustForwardedFor) app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeaders>();
app.UseExceptionHandler();
app.UseStatusCodePages(); // every error is ProblemDetails, the library's bare 401/404 included
app.UseDefaultFiles();
app.UseStaticFiles(); // the SPA (wwwroot): same origin, no CORS
app.UseRouting();
app.UseMiddleware<RequireCustomHeader>();
app.UseAuthentication();
app.UseMiddleware<CellBinding>();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/healthz", (CellRegistry cells) => Results.Ok(new { status = "ok", cells = cells.Count }));
app.MapSandbox();
// The library's API, as shipped, for its windows: it runs against the visitor's cell (CellBinding), as the signed-in person.
// MapVetoable() maps all of it, the page's event stream (/vetoable/events) included: each request reads its cell's store, and
// the stream keeps one reader per store (each cell's database is its own source). The agent's runs and chat live in the cell's
// services, not the host's, so MapVetoable() cannot see them registered: they are mapped here.
app.MapVetoable();
app.MapVetoableAgentRuns();
app.MapVetoableAgentChat();
app.MapFallbackToFile("index.html");
app.Run();

/// <summary>The partial class lets tests start the host (WebApplicationFactory).</summary>
public partial class Program;
