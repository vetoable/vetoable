using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Mcp;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §7 (design window 8): an agent's profile and what it sees acting for a person, from its own tools.</summary>
public class AgentTests
{
    private const string A = "/vetoable/agents";

    private static WebShop Shop(string? admins = "nora") => new(b => { if (admins is not null) b.Configuration["Vetoable:Admins"] = admins; });

    private static Task<(int Status, JsonElement Body, string? ETag)> Get(WebShop shop, string? who, string path) =>
        shop.Http(who is null ? null : shop.Token(who)).Send(HttpMethod.Get, path);

    private static List<string> Names(JsonElement view, string kind, string reason) => view.GetProperty("notVisible").EnumerateArray()
        .Where(n => n.GetProperty("kind").GetString() == kind && n.GetProperty("reason").GetProperty("code").GetString() == reason)
        .Select(n => n.GetProperty("name").GetString()!).ToList();

    [Fact]
    public async Task What_the_agent_sees_for_me_is_its_own_tools_answers_byte_for_byte()
    {
        await using var shop = Shop();
        var (status, view, _) = await Get(shop, "jordan", $"{A}/agent:refunds/view");
        Assert.Equal(200, status);
        Assert.Equal(("agent:refunds", "jordan", "declared"), (view.GetProperty("agent").GetString(), view.GetProperty("actingFor").GetString(), view.GetProperty("profile").GetString()));
        // Not a copy: the same AIFunctions the agent gets, called here, answer the same bytes.
        var tools = shop.Services.GetRequiredService<VetoableToolset>().CreateTools(Principal.Human("jordan").Via(Principal.Agent("agent:refunds")));
        var model = await tools.Single(t => t.Name == "describe_model").InvokeAsync(new AIFunctionArguments());
        Assert.Equal(model is JsonElement e ? e.GetRawText() : JsonSerializer.Serialize(model, JsonSerializerOptions.Web), view.GetProperty("raw").GetProperty("describeModel").GetString());
        Assert.Equal(["Order", "Refund"], view.GetProperty("raw").GetProperty("describeEntity").EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["Order", "Refund"], view.GetProperty("entities").EnumerateArray().Select(x => x.GetProperty("name").GetString()).Order());
        Assert.Contains("refunds_issue", view.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
        var refund = Assert.Single(view.GetProperty("canPropose").EnumerateArray());
        Assert.Equal(("refunds.issue", "Refund", 2), (refund.GetProperty("action").GetString(), refund.GetProperty("label").GetString(), refund.GetProperty("approvals").GetInt32()));
        Assert.Contains("TaxRate", Names(view, "entity", "not-in-profile"));
        Assert.Contains("vetoable.update_fields", Names(view, "action", "not-in-profile"));
        Assert.Equal(["Order.Customer"], Names(view, "field", "masked"));
        Assert.Equal(["refunds.issue"], view.GetProperty("ceiling").GetProperty("actions").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task What_a_person_may_not_read_the_agent_does_not_see_for_them_and_says_why()
    {
        await using var shop = Shop();
        var view = (await Get(shop, "nora", $"{A}/agent:refunds/view?for=bob")).Body; // bob may read nothing
        Assert.Equal("bob", view.GetProperty("actingFor").GetString());
        Assert.Empty(view.GetProperty("entities").EnumerateArray());
        Assert.Equal(["Order", "Refund"], Names(view, "entity", "person-cannot-read").Order());
        Assert.Contains("TaxRate", Names(view, "entity", "not-in-profile")); // the profile first: it is the ceiling
    }

    [Fact]
    public async Task Profiles_and_someone_elses_view_are_for_administrators_the_right_closed_by_default()
    {
        await using var shop = Shop();
        var (status, list, _) = await Get(shop, "nora", A);
        Assert.Equal(200, status);
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(("agent:refunds", "declared"), (item.GetProperty("id").GetString(), item.GetProperty("source").GetString()));
        Assert.Equal(["Order", "Refund"], item.GetProperty("entities").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(403, (await Get(shop, "jordan", A)).Status);
        Assert.Equal(403, (await Get(shop, "jordan", $"{A}/agent:refunds/view?for=priya")).Status);
        Assert.Equal(200, (await Get(shop, "jordan", $"{A}/agent:refunds/view?for=jordan")).Status); // naming myself is "me"
        Assert.Equal(404, (await Get(shop, "jordan", $"{A}/agent:nobody/view")).Status); // no profile, no agent
        Assert.Equal(404, (await Get(shop, "jordan", $"{A}/*/view")).Status);

        await using var closed = Shop(admins: null);
        Assert.Equal(403, (await Get(closed, "nora", A)).Status);
        var auth = shop.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.False(await auth.CanAdministerAsync(Principal.Human("nora").Via(Principal.Agent("agent:refunds")), default));
        Assert.False(await ((IVetoableAuthorizer)new HostsOwn()).CanAdministerAsync(Principal.Human("nora"), default));
    }

    private sealed class HostsOwn : IVetoableAuthorizer
    {
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }
}

/// <summary>Review (e2-agents): with the default profile on, only "*" answers with it; a made-up id is not an agent.</summary>
public class DefaultProfileViewTests
{
    [Fact]
    public async Task The_default_profile_is_seen_as_star_and_an_unknown_agent_is_404()
    {
        using var db = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        db.Open();
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        b.Configuration["Vetoable:Admins"] = "nora";
        b.Services.AddDbContext<PlainDb>(o => Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions.UseSqlite(o, db));
        b.Services.AddScoped<PlainService>();
        b.Services.AddVetoable<PlainDb>(v => v.Json = Vetoable.VetoableJson.Parse(
            """{ "actions": { "invoices.pay": { "method": "Vetoable.AspNetCore.Tests.PlainService.Pay" } } }""")); // no profile declared: the default is on
        b.Services.AddAuthentication("cookie").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ShopCookie>("cookie", null);
        await using var app = b.Build();
        app.UseAuthentication();
        app.MapVetoableAgents();
        await app.StartAsync();
        using (var scope = app.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<PlainDb>().Database.EnsureCreated();
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Add("Cookie", $"{ShopCookie.Name}=nora");

        var list = (await http.Send(HttpMethod.Get, "/vetoable/agents")).Body.GetProperty("items");
        Assert.Equal(("*", "default"), (list[0].GetProperty("id").GetString(), list[0].GetProperty("source").GetString()));
        var (status, star, _) = await http.Send(HttpMethod.Get, "/vetoable/agents/*/view");
        Assert.Equal(200, status);
        Assert.Equal(("*", "default"), (star.GetProperty("agent").GetString(), star.GetProperty("profile").GetString()));
        Assert.Contains("invoices_pay", star.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(404, (await http.Send(HttpMethod.Get, "/vetoable/agents/agent:made-up/view")).Status);
    }
}
