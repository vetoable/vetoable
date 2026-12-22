using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design task 6: the built-in rate limiter, emails that never leave the cell, and the seed data.</summary>
public sealed class LimitsTests
{
    [Fact]
    public async Task One_new_cell_more_than_the_limit_from_one_address_is_429_in_words()
    {
        await using var host = new SandboxHost(settings: ("Sandbox:Limits:CellsPerMinutePerIp", "3"));
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Created, (await host.Visitor().PostAsync("/sandbox/session", null)).StatusCode);
        var res = await host.Visitor().PostAsync("/sandbox/session", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, res.StatusCode);
        Assert.Equal("Slow down a little — try again in a few seconds.", (await SandboxHost.Json(res)).GetProperty("detail").GetString());
        Assert.True(res.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task Opening_the_page_again_with_a_live_cell_spends_no_permit()
    {
        await using var host = new SandboxHost(settings: ("Sandbox:Limits:CellsPerMinutePerIp", "2"));
        var visitor = host.Visitor();
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync("/sandbox/session", null)).StatusCode);
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsync("/sandbox/session", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await host.Visitor().PostAsync("/sandbox/session", null)).StatusCode); // a permit is left
    }

    [Fact]
    public async Task Pages_carry_the_security_headers_and_no_server_name()
    {
        await using var host = new SandboxHost();
        var res = await host.Visitor().GetAsync("/healthz");
        Assert.Equal(SecurityHeaders.Csp, res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", SecurityHeaders.Csp);
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());
        Assert.False(res.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Complaints_are_limited_per_cell()
    {
        await using var host = new SandboxHost(settings: ("Sandbox:Limits:ComplaintsPer10MinutesPerCell", "2"));
        var a = await host.SessionAsync();
        var b = await host.SessionAsync();
        object complaint = new { orderId = 10249, amount = 10, text = "Late delivery." };
        Assert.Equal(HttpStatusCode.Accepted, (await a.PostAsJsonAsync("/sandbox/complaints", complaint)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await a.PostAsJsonAsync("/sandbox/complaints", complaint)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.PostAsJsonAsync("/sandbox/complaints", complaint)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.PostAsync("/sandbox/break/trick", null)).StatusCode); // a complaint too
        Assert.Equal(HttpStatusCode.Accepted, (await b.PostAsJsonAsync("/sandbox/complaints", complaint)).StatusCode); // another cell
    }

    [Fact]
    public async Task Writes_are_limited_per_cell_the_librarys_endpoints_included_and_reads_are_not()
    {
        await using var host = new SandboxHost(settings: ("Sandbox:Limits:WritesPerMinutePerCell", "3"));
        var a = await host.SessionAsync();
        // Three writes (any amounts): the fourth write of the minute is refused.
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync("/sandbox/meanwhile", new { orderId = 10249, amount = 20m + i })).StatusCode);
        var limited = await a.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{Guid.NewGuid()}/approve", new { }));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/sandbox/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await (await host.SessionAsync()).PostAsync("/sandbox/meanwhile", null)).StatusCode); // another cell
    }

    [Fact]
    public async Task The_library_windows_writes_with_a_token_and_no_cookie_are_limited_per_cell_too()
    {
        await using var host = new SandboxHost(settings: ("Sandbox:Limits:WritesPerMinutePerCell", "3"));
        // Two visitors' windows: tokens, no cookie (as @vetoable/elements sends them). Each cell has its own three writes.
        var a = await host.WindowAsync(host.Visitor(), "nora");
        var b = await host.WindowAsync(host.Visitor(), "nora");
        async Task<HttpStatusCode> Write(HttpClient w) => (await w.PostAsJsonAsync($"/vetoable/changesets/{Guid.NewGuid()}/approve", new { })).StatusCode;
        for (var i = 0; i < 3; i++) Assert.NotEqual(HttpStatusCode.TooManyRequests, await Write(a));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Write(a));
        // B never shared A's bucket: its three writes are its own, and its fourth is refused in turn.
        for (var i = 0; i < 3; i++) Assert.NotEqual(HttpStatusCode.TooManyRequests, await Write(b));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Write(b));
    }

    [Fact]
    public async Task Emails_go_to_the_cells_outbox_and_nowhere_else()
    {
        await using var cell = await CellTestKit.Factory().CreateAsync();
        var handlers = cell.Services.GetServices<IVetoableEffectHandler>().Where(h => h.Kind == "email").ToList();
        Assert.IsType<SandboxEmails>(Assert.Single(handlers));
        var sandboxAssembly = typeof(SandboxEmails).Assembly;
        Assert.DoesNotContain(sandboxAssembly.GetReferencedAssemblies(), a => a.Name is "System.Net.Mail" or "MailKit");
    }

    [Fact]
    public async Task The_seed_reads_like_a_real_shop_and_no_address_can_receive_mail()
    {
        await using var cell = await CellTestKit.Factory().CreateAsync();
        await using var scope = cell.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
        var customers = await db.Customers.AsNoTracking().ToListAsync();
        Assert.All(customers, c => Assert.EndsWith(".example", c.Email));
        Assert.Equal("jordan.ellis@alfreds-futterkiste.example", customers.Single(c => c.Id == 1).Email);
        Assert.Equal("martine.rance@folies-gourmandes.example", customers.Single(c => c.Company == "Folies gourmandes").Email);
        var orders = await db.Orders.AsNoTracking().ToListAsync();
        Assert.Equal(40, orders.Count);
        Assert.Contains(orders, o => o.Total % 1 != 0); // cents, not round test numbers
        Assert.Equal(1284.60m, orders.Single(o => o.Id == 10248).Total);
    }
}
