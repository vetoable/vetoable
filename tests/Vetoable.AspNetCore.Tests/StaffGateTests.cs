using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// Review (e2-chat-meta), ADR 0016 §9: with the vetoable:staff policy, a signed-in user who does not meet it - a shopper of the
/// same site - gets nothing from Vetoable: no staff endpoint, no MCP, no right an agent could use for them.
/// </summary>
public class StaffGateTests
{
    /// <summary>
    /// The shop where shoppers sign in like the staff: "sam" is a shopper with the support role but not staff. It serves the
    /// windows too (MapVetoableUi): their two routes are a public file, everything else under /vetoable/ is staff only.
    /// </summary>
    private static WebShop Shop(Action<WebApplication>? map = null)
    {
        var shop = new WebShop(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireRole("staff"))),
            map: app => { app.MapVetoableUi(); map?.Invoke(app); });
        foreach (var who in new[] { "jordan", "priya", "marcus" }) shop.Users.Roles[who].Add("staff");
        shop.Users.Roles["sam"] = ["support"];
        return shop;
    }

    /// <summary>
    /// Every endpoint this host mapped under /vetoable/ (but /meta, which answers anyone signed in), found by its route, not by
    /// its tag: a new endpoint is in the table by itself, and one without its VetoableFeature tag fails here on its own.
    /// </summary>
    private static List<(string Method, string Path)> StaffRoutes(WebShop shop)
    {
        var endpoints = shop.Services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith("/vetoable/", StringComparison.Ordinal)
                        && !e.RoutePattern.RawText!.TrimEnd('/').EndsWith("/vetoable/meta", StringComparison.Ordinal)
                        // The windows' bundle, exactly its two routes, is a public file, not the API (ADR 0016 §17, UiTests).
                        && !UiRoutes.Contains("/" + e.RoutePattern.RawText!.TrimStart('/')))
            .ToList();
        var untagged = endpoints.Where(e => e.Metadata.GetMetadata<VetoableFeature>() is null).Select(e => e.RoutePattern.RawText).ToList();
        Assert.True(untagged.Count == 0, "Without a VetoableFeature tag: " + string.Join(", ", untagged));
        return endpoints.SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => (m, Path(e.RoutePattern.RawText!))))
            .Distinct().ToList();
    }

    /// <summary>The two routes of MapVetoableUi: the only public ones under /vetoable/ besides /meta.</summary>
    private static readonly HashSet<string> UiRoutes = new(StringComparer.Ordinal)
    {
        $"{VetoableUi.DefaultPrefix}/{{hash}}/{VetoableUi.FileName}",
        $"{VetoableUi.DefaultPrefix}/{VetoableUi.FileName}",
    };

    /// <summary>Every route pattern under /vetoable/ui/ the shop mapped.</summary>
    private static List<string> RoutesUnderUi(WebShop shop) =>
        shop.Services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>()
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith(VetoableUi.DefaultPrefix + "/", StringComparison.Ordinal))
            .Distinct().ToList();

    [Fact]
    public async Task The_windows_bundle_is_the_only_public_thing_under_ui_and_a_user_who_is_not_staff_gets_it()
    {
        await using var shop = Shop();
        Assert.Equal(UiRoutes.OrderBy(p => p), RoutesUnderUi(shop).OrderBy(p => p)); // nothing else lives under /vetoable/ui/
        // The shopper, signed in, is not staff: the public file still answers (a plain client: the answer is JavaScript).
        var sam = shop.App.GetTestClient();
        sam.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", shop.Token("sam"));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await sam.GetAsync(VetoableUi.Path)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await sam.GetAsync($"{VetoableUi.DefaultPrefix}/{VetoableUi.FileName}")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await sam.GetAsync("/vetoable/changesets")).StatusCode); // and the API does not
    }

    [Fact]
    public async Task A_data_endpoint_mapped_under_ui_is_not_public_by_its_path_the_table_takes_it()
    {
        // The self-check: something else under /vetoable/ui/ (here an untagged data endpoint) is no part of the bundle's two
        // routes, so the staff table holds it - and it fails there, as any untagged or ungated staff endpoint does.
        await using var shop = Shop(app => app.MapGet(VetoableUi.DefaultPrefix + "/x", () => new { secret = 1 }));
        Assert.Contains(VetoableUi.DefaultPrefix + "/x", RoutesUnderUi(shop));
        var caught = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => StaffRoutes(shop));
        Assert.Contains("/vetoable/ui/x", caught.Message);
    }

    private static string Path(string pattern) => "/" + pattern.TrimStart('/')
        .Replace("{id:guid}", Guid.NewGuid().ToString()).Replace("{id}", "x").Replace("{entity}", "Order") + "?key=1048";

    [Fact]
    public async Task With_the_policy_a_user_who_is_not_staff_gets_403_from_every_staff_endpoint()
    {
        await using var shop = Shop();
        var routes = StaffRoutes(shop);
        Assert.True(routes.Count >= 20, $"only {routes.Count} routes found");
        var sam = shop.Http(shop.Token("sam"));
        foreach (var (method, path) in routes)
        {
            // Headers only, with a short timeout: an ungated stream answers 200 and never ends - it must fail here, not hang.
            using var request = new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = method == "POST" ? System.Net.Http.Json.JsonContent.Create(new { }) : null,
            };
            request.Headers.Add("X-Vetoable-Request", "1"); // as Send does: the wire contract
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var answer = await sam.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.True((int)answer.StatusCode == 403, $"{method} {path}: {(int)answer.StatusCode}");
            var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(timeout.Token)).RootElement; // a 403 problem: short
            Assert.True(body.GetProperty("code").GetString() == "forbidden", $"{method} {path}: {body}");
        }
        Assert.Equal(200, (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/changesets")).Status); // staff pass
        var meta = (await sam.Send(HttpMethod.Get, "/vetoable/meta")).Body; // /meta answers, and says so
        Assert.False(meta.GetProperty("me").GetProperty("staff").GetBoolean());
        Assert.True((await shop.Http(shop.Token("jordan")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("me").GetProperty("staff").GetBoolean());
    }

    [Fact]
    public async Task With_the_policy_a_user_who_is_not_staff_cannot_propose_through_MCP_or_an_agent_and_cannot_approve()
    {
        await using var shop = Shop();
        await using var mcp = await shop.Mcp(shop.Token("sam"));
        var text = WebShop.Text(await mcp.CallToolAsync("refunds_issue", new Dictionary<string, object?> { ["orderId"] = 1048, ["amount"] = 5, ["reason"] = "x" }));
        Assert.Contains("staff", text);
        var service = shop.Services.GetRequiredService<ChangeSetService>();
        var call = shop.Services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" });
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ProposeAsync(call, Principal.Human("sam").Via(Principal.Agent("agent:refunds")), InitiatorKind.Agent));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));

        var cs = await service.ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human); // staff may
        shop.Users.Roles["sam"] = ["manager"]; // an approver's role, still not staff
        Assert.False(await service.MayApproveAsync(Principal.Human("sam"), cs));
    }

    [Fact]
    public async Task Without_the_policy_Vetoable_says_once_that_any_signed_in_user_is_staff_and_with_it_says_nothing()
    {
        await using var open = new WebShop();
        Assert.Single(open.Services.GetRequiredService<VetoableHealth>().Warnings, w => w == VetoableStaff.Warning); // many Map* calls, one warning
        await using var gated = Shop();
        Assert.DoesNotContain(gated.Services.GetRequiredService<VetoableHealth>().Warnings, w => w == VetoableStaff.Warning);
    }
}
