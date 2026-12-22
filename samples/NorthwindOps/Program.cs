using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using NorthwindOps;
using Vetoable;
using Vetoable.Agent;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// --- the shop (shared with the public sandbox): the app as it was, the one line AddVetoable<OpsContext>(), the assistant ---
var feed = new DemoFeed(TimeProvider.System); // the sandbox page shows what happened outside the audit log
builder.Services.AddSingleton(feed);
builder.Services.AddNorthwindOps(o => o.UseSqlite(builder.Configuration.GetConnectionString("ops") ?? "Data Source=northwindops.db"), feed.OnAgentStep);

// --- the demo around it: delivery of emails, a demo sign-in, the approvals page ---
builder.Services.AddVetoableBackground<OpsContext>(o => o.Interval = TimeSpan.FromSeconds(1));
builder.Services.AddSingleton<LogEmails>();
builder.Services.AddSingleton<IVetoableEffectHandler>(sp => sp.GetRequiredService<LogEmails>());
builder.Services.AddAuthentication(DemoSignIn.Scheme).AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, DemoSignIn>(DemoSignIn.Scheme, null);
builder.Services.AddAuthorization();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, DemoAuthState>();

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
    db.Database.EnsureCreated();
    OpsContext.Seed(db);
}

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets(); // blazor.web.js: without it the approvals page never becomes interactive (found by the browser tests)

// Chat: a signed-in person talks to the agent; the agent acts for them.
app.MapPost("/chat", async (HttpContext http, ChatRequest body, AgentChat chat) =>
{
    if (ChangeSetEventStream.Person(http) is not { } me) return Results.Unauthorized();
    var steps = new List<AgentStep>();
    await foreach (var step in chat.SendAsync($"chat:{me.Id}", me.Via(Principal.Agent("agent:assistant")), body.Text, http.RequestAborted)) steps.Add(step);
    return Results.Ok(steps);
});
app.MapGet("/chat/{user}/messages", async (string user, HttpContext http, IAgentConversationStore store) =>
    ChangeSetEventStream.Person(http)?.Id != user ? Results.NotFound() // only your own chat
        : Results.Ok((await store.GetAsync($"chat:{user}", default))?.Messages.Where(m => m.Role == ChatRole.Assistant && m.Text.Length > 0).Select(m => m.Text) ?? []));
app.MapVetoableChangeSets();
app.MapRazorComponents<NorthwindOps.Components.App>().AddInteractiveServerRenderMode();
app.Run();

public sealed record ChatRequest(string Text);

/// <summary>The partial class lets tests start the app (WebApplicationFactory).</summary>
public partial class Program;
