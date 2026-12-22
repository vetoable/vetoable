using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Vetoable.Sandbox.Cells;
using Vetoable.Sandbox.Identity;

namespace Vetoable.Sandbox.Tests;

/// <summary>Design §5 "Identity": the four refusals and the one way in (approve as Nora, inside your own cell).</summary>
public sealed class IdentityTests : IAsyncLifetime
{
    private SandboxHost _host = null!;
    public Task InitializeAsync() { _host = new SandboxHost(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task The_dev_samples_X_Demo_User_header_is_never_accepted(string environment)
    {
        await using var host = new SandboxHost(environment);
        var visitor = await host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        foreach (var path in new[] { "/vetoable/changesets", $"/vetoable/changesets/{id}" })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Add("X-Demo-User", "nora");
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(req)).StatusCode);
        }
        var approve = new HttpRequestMessage(HttpMethod.Post, $"/vetoable/changesets/{id}/approve") { Content = JsonContent.Create(new { }) };
        approve.Headers.Add("X-Demo-User", "nora");
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(approve)).StatusCode);
    }

    /// <summary>The roles as in the eShop trial (product map §6): Priya asks, Marcus and Nora approve; the assistant acts for Priya.</summary>
    [Fact]
    public void Priya_asks_Marcus_and_Nora_approve_as_in_the_eShop_trial()
    {
        Assert.Equal(["priya", "nora", "marcus"], SandboxSignIn.People.Select(p => p.Id));
        Assert.Equal(["nora", "marcus"], SandboxSignIn.People.Where(p => p.MayApprove).Select(p => p.Id));
        Assert.Equal(["nora", "marcus"], Vetoable.Sandbox.Cells.CellFactory.Approvers);
        Assert.Equal("priya", NorthwindOps.ComplaintTrigger.Priya.Id); // the shop's assistant acts for the one who asks
    }

    [Fact]
    public async Task X_Sandbox_As_without_the_cookie_is_401()
    {
        var stranger = _host.Visitor();
        var res = await stranger.SendAsync(SandboxHost.As("nora", HttpMethod.Get, "/vetoable/changesets"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_cookie_not_issued_by_this_host_is_401()
    {
        var forged = _host.Visitor();
        forged.DefaultRequestHeaders.Add("Cookie", $"{SandboxSession.Cookie}=not-a-protected-value");
        Assert.Equal(HttpStatusCode.Unauthorized, (await forged.SendAsync(SandboxHost.As("nora", HttpMethod.Get, "/vetoable/changesets"))).StatusCode);
    }

    [Fact]
    public async Task Someone_outside_the_three_people_is_401()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(SandboxHost.As("jordan", HttpMethod.Get, "/vetoable/changesets"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.SendAsync(SandboxHost.As("jordan", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }))).StatusCode);
    }

    [Fact]
    public async Task A_change_of_cell_A_is_not_found_with_the_cookie_of_cell_B()
    {
        var a = await _host.SessionAsync();
        var b = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(a);
        Assert.Equal(HttpStatusCode.NotFound, (await b.SendAsync(SandboxHost.As("nora", HttpMethod.Get, $"/vetoable/changesets/{id}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }))).StatusCode);
        Assert.Equal(0, (await SandboxHost.StateAsync(b)).GetProperty("changesets").GetArrayLength());
    }

    [Fact]
    public async Task Priya_approves_in_her_own_cell()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        var res = await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }));
        var body = await SandboxHost.Json(res);
        Assert.True(res.IsSuccessStatusCode, body.ToString());
        Assert.Equal("Applied", body.GetProperty("status").GetString()); // $49.90: one approval (RefundApprovalPolicy)
        Assert.Equal(1, body.GetProperty("approvals").GetInt32());
    }

    [Fact]
    public async Task A_write_without_a_custom_header_is_refused()
    {
        var visitor = _host.Visitor(csrfHeader: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync("/sandbox/session", null)).StatusCode);
        visitor.DefaultRequestHeaders.Add("X-Requested-With", "fetch");
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync("/sandbox/session", null)).StatusCode);
    }

    [Fact]
    public async Task The_librarys_writes_ride_on_the_cookie_so_they_need_X_Vetoable_Request_and_it_is_enough_for_the_sandbox_too()
    {
        var visitor = await _host.SessionAsync();
        var id = await SandboxHost.ProposedRefundAsync(visitor);
        var refused = await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Post, $"/vetoable/changesets/{id}/approve", new { }, vetoableHeader: false));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("csrf-header-missing", (await SandboxHost.Json(refused)).GetProperty("code").GetString());
        var shown = await SandboxHost.Json(await visitor.SendAsync(SandboxHost.As("nora", HttpMethod.Get, $"/vetoable/changesets/{id}")));
        Assert.Equal("Pending", shown.GetProperty("status").GetString()); // nothing happened

        var spa = _host.Visitor(csrfHeader: false);
        spa.DefaultRequestHeaders.Add("X-Vetoable-Request", "1"); // one header for every write of the SPA
        Assert.Equal(HttpStatusCode.Created, (await spa.PostAsync("/sandbox/session", null)).StatusCode);
    }

    [Fact]
    public async Task A_cookie_whose_cell_is_gone_answers_410_and_a_new_session_says_it_expired()
    {
        var visitor = await _host.SessionAsync();
        var cells = _host.App.Services.GetRequiredService<CellRegistry>();
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/sandbox/state")).StatusCode);
        foreach (var id in CellIds(cells)) await cells.RemoveAsync(id, "expired"); // as the idle TTL would

        var gone = await visitor.GetAsync("/sandbox/state");
        Assert.Equal(HttpStatusCode.Gone, gone.StatusCode);
        Assert.Equal("expired", (await SandboxHost.Json(gone)).GetProperty("reason").GetString()); // not "restarted" (QA M3)
        var again = await visitor.PostAsync("/sandbox/session", null);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.True((await SandboxHost.Json(again)).GetProperty("expired").GetBoolean());
        Assert.False((await SandboxHost.Json(again)).GetProperty("restarted").GetBoolean()); // it ended; the host did not restart (QA M3)
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/sandbox/state")).StatusCode);
    }

    [Fact]
    public void The_host_does_not_start_without_Sandbox_Enabled()
    {
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("Sandbox:Enabled", "false"));
        var ex = Assert.ThrowsAny<Exception>(() => app.CreateClient());
        Assert.Contains("Sandbox:Enabled=true", ex.ToString());
    }

    private static IEnumerable<string> CellIds(CellRegistry cells) =>
        ((System.Collections.Concurrent.ConcurrentDictionary<string, Cell>)typeof(CellRegistry)
            .GetField("_cells", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(cells)!).Keys.ToList();
}
