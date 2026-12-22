using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0026 point 10: a package's endpoints under /vetoable/&lt;id&gt; inside the core's guards, and its console sections in /meta by right. Test code.</summary>
public class PackageEndpointTests
{
    private sealed class Package : IVetoablePackage
    {
        public string PackageId => "fake";
        public string Name => "Fake";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
        public IReadOnlyList<string> Rights => ["lessons.manage"];
    }

    private sealed class Endpoints(string id = "fake") : IVetoableEndpoints
    {
        public string PackageId => id;
        public void Map(RouteGroupBuilder group)
        {
            group.MapGet("hello", () => Results.Json(new { hello = "world" }));
            group.MapPost("write", () => Results.Json(new { done = true }));
            group.MapGet("forbidden", IResult () => throw new VetoableForbiddenException("Not for you."));
            group.MapGet("refused", IResult () => throw new VetoableException("No."));
        }
    }

    private sealed class Section(string id, string? right, string script = "/fake/console.js", string group = "main") : IVetoableConsoleExtension
    {
        public string Id => id;
        public string Title => "Lessons " + id;
        public string Group => group;
        public string Script => script;
        public string Element => "fake-page";
        public string? Right => right;
    }

    private static WebShop Shop(Action<WebApplicationBuilder>? more = null) => new(b =>
    {
        b.Services.AddVetoablePackage(new Package());
        b.Services.AddVetoableEndpoints(new Endpoints());
        b.Services.AddVetoableConsoleExtension(new Section("lessons", "lessons.manage"));
        b.Services.AddVetoableConsoleExtension(new Section("about", null, group: "admin"));
        b.Configuration["Vetoable:Rights:lessons.manage"] = "priya";
        more?.Invoke(b);
    }, map: app => app.MapVetoablePackages());

    [Fact]
    public async Task A_packages_endpoints_are_mapped_under_its_id_and_a_person_is_required_an_agent_or_a_stranger_is_not_one()
    {
        await using var shop = Shop();
        var (status, body, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/fake/hello");
        Assert.Equal((200, "world"), (status, body.GetProperty("hello").GetString()));
        Assert.Equal(401, (await shop.Http(null).Send(HttpMethod.Get, "/vetoable/fake/hello")).Status);
        Assert.Equal(401, (await shop.Http(shop.Token("priya", actor: "agent:assistant")).Send(HttpMethod.Get, "/vetoable/fake/hello")).Status); // never through an agent
        Assert.Equal(401, (await shop.Http(shop.Token("priya", customer: true)).Send(HttpMethod.Get, "/vetoable/fake/hello")).Status);
        Assert.Equal(200, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, "/vetoable/fake/write", new { })).Status);
    }

    [Fact]
    public async Task What_a_package_throws_becomes_a_problem_in_vetoables_words_and_the_staff_policy_applies()
    {
        await using var shop = Shop(b => b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireRole("staff"))));
        shop.Users.Roles["priya"] = ["staff"];
        var (status, problem, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/fake/forbidden");
        Assert.Equal(403, status);
        Assert.Equal("Not for you.", problem.GetProperty("detail").GetString());
        Assert.Equal(422, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/fake/refused")).Status);
        Assert.Equal(403, (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, "/vetoable/fake/hello")).Status); // not staff: the core's gate, not the package's
    }

    [Fact]
    public async Task Meta_lists_the_sections_a_person_has_the_right_to_and_leaves_out_the_others()
    {
        await using var shop = Shop();
        var mine = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("extensions").EnumerateArray().ToList();
        Assert.Equal(["lessons", "about"], mine.Select(x => x.GetProperty("id").GetString()));
        Assert.Equal(("main", "/fake/console.js", "fake-page", "lessons.manage"), (mine[0].GetProperty("group").GetString(), mine[0].GetProperty("script").GetString(), mine[0].GetProperty("element").GetString(), mine[0].GetProperty("right").GetString()));
        Assert.Equal(JsonValueKind.Null, mine[1].GetProperty("right").ValueKind);
        var other = (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("extensions").EnumerateArray().ToList();
        Assert.Equal(["about"], other.Select(x => x.GetProperty("id").GetString())); // no right, no section
    }

    [Fact]
    public void Registration_refuses_endpoints_of_no_package_a_module_on_another_site_and_names_that_are_not_names()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("xx", null, script: "https://elsewhere.example/x.js")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("xx", null, script: "//elsewhere.example/x.js")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("Bad Id", null)));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("xx", "nodot")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("xx", null, group: "top")));
        var twice = new ServiceCollection().AddVetoableConsoleExtension(new Section("xx", null));
        Assert.Throws<InvalidOperationException>(() => twice.AddVetoableConsoleExtension(new Section("xx", null)));
        Assert.Throws<InvalidOperationException>(() => new WebShop(b => b.Services.AddVetoableEndpoints(new Endpoints("ghost")), map: app => app.MapVetoablePackages())); // no package 'ghost'
        // A first segment the host already maps under /vetoable is taken, whatever the reserved list says.
        Assert.Throws<InvalidOperationException>(() => new WebShop(b => { b.Services.AddVetoablePackage(new Package()); b.Services.AddVetoableEndpoints(new Endpoints()); },
            map: app => { app.MapGet("/vetoable/fake/own", () => "x"); app.MapVetoablePackages(); }));
    }
}

/// <summary>The card slot of a console section (ADR 0026 point 6) and the trial conversation's right.</summary>
public class PackageSlotTests
{
    private sealed class Package : IVetoablePackage
    {
        public string PackageId => "fake";
        public string Name => "Fake";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
    }

    private sealed class Section(string? source, string? element, string script = "/fake/console.js") : IVetoableConsoleExtension
    {
        public string Id => "lessons";
        public string Title => "Lessons";
        public string Script => script;
        public string Element => "fake-page";
        public string? CardSource => source;
        public string? CardElement => element;
    }

    [Fact]
    public async Task Meta_tells_the_console_which_element_fills_the_card_slot_for_which_source()
    {
        await using var shop = new WebShop(b => { b.Services.AddVetoablePackage(new Package()); b.Services.AddVetoableConsoleExtension(new Section("fake", "fake-used")); });
        var x = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("extensions").EnumerateArray().Single();
        Assert.Equal(("fake", "fake-used"), (x.GetProperty("cardSource").GetString(), x.GetProperty("cardElement").GetString()));
    }

    [Fact]
    public void The_slot_needs_both_halves_a_real_source_and_an_element_name_and_a_script_has_no_backslash()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("fake", null)));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section(null, "fake-used")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("audit", "fake-used"))); // a core route is no source
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("fake", "notanelement")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section(null, null, script: "/fake\\..\\x.js")));
        new ServiceCollection().AddVetoableConsoleExtension(new Section("fake", "fake-used"));
    }

    [Fact]
    public async Task A_trial_conversation_needs_the_named_right_and_says_so_in_its_answer()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:Rights:trial.create"] = "priya");
        Assert.Equal(403, (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/agents/chat/conversations", new { trial = true })).Status);
        var (status, body, _) = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, "/vetoable/agents/chat/conversations", new { trial = true });
        Assert.Equal((201, true), (status, body.GetProperty("isTrial").GetBoolean()));
        var ordinary = await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/agents/chat/conversations");
        Assert.Equal((201, false), (ordinary.Status, ordinary.Body.GetProperty("isTrial").GetBoolean()));
    }
}
