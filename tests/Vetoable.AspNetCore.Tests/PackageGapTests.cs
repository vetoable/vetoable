using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0026 points 19, 21, 23 and 24 over HTTP and on the card: the fake package (test code) describes its rows, reads them by resource, uses the helpers and serves its script.</summary>
public class PackageGapTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    private static Shop Make() => new(extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));

    private static async Task<PersonChangeSet> Card(Shop shop, Principal me, ChangeSet cs)
    {
        using var scope = shop.Services.CreateScope();
        return await PeopleView.ShowAsync(scope.ServiceProvider, me, cs, readNow: true, default);
    }

    // ---- 21: people's words for a package's entities -----------------------------------------------------------------

    [Fact]
    public async Task The_card_shows_a_packages_display_names_and_flags_its_technical_field_while_the_fingerprint_keeps_it()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add", new { id = 1, text = "first" }), Jordan, InitiatorKind.Human);
        var card = await Card(shop, Priya, cs);
        var note = card.Changes.Single();
        Assert.Equal("Note", note.EntityLabel); // [Label("Note")], not "Fake note"
        Assert.Equal("Words", note.Fields.Single(f => f.Field == "Text").Label); // [Label("Words")] on the field
        Assert.True(note.Fields.Single(f => f.Field == "Epoch").IsTechnical); // [Technical]: sent, flagged, so an approver can open it...
        Assert.False(note.Fields.Single(f => f.Field == "Text").IsTechnical);
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f.Field == "Epoch"); // ...and in the diff...
        var other = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add", new { id = 2, text = "first" }), Jordan, InitiatorKind.Human);
        Assert.NotEqual(cs.Fingerprint, other.Fingerprint); // (different key)
        var withEpoch = cs.Diff with { Changes = cs.Diff.Changes.Select(c => c with { Fields = c.Fields.Select(f => f.Field == "Epoch" ? f with { After = "7" } : f).ToList() }).ToList() };
        Assert.NotEqual(cs.Fingerprint, DiffFingerprint.Compute(withEpoch)); // ...and in the fingerprint
        Assert.Contains("Note", card.Title + " " + string.Join(" ", card.Changes.Select(c => c.EntityLabel)));
    }

    [Fact]
    public async Task An_apps_own_entity_is_unchanged_by_the_attributes_a_package_reads_only_its_own()
    {
        await using var shop = Make();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Jordan, InitiatorKind.Human);
        var order = (await Card(shop, Priya, cs)).Changes.Single();
        Assert.Equal("Order", order.EntityLabel);
        Assert.Contains(order.Fields, f => f.Field == "InternalNote" || f.Field == "Status");
    }

    [Fact]
    public async Task A_technical_entity_of_a_package_is_marked_on_its_rows_while_they_stay_in_the_diff_and_the_fingerprint()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.gated", new { id = 9 }), Jordan, InitiatorKind.Human);
        var card = await Card(shop, Priya, cs);
        Assert.True(card.Changes.Single(c => c.Entity == "FakeGate").IsTechnical);
        Assert.False(card.Changes.Single(c => c.Entity == "FakeNote").IsTechnical);
        Assert.Contains(cs.Diff.Changes, c => c.Entity == "FakeGate");
        var plain = await Card(shop, Priya, await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Jordan, InitiatorKind.Human));
        Assert.All(plain.Changes, c => Assert.False(c.IsTechnical));
    }

    // ---- 27: one visibility rule ---------------------------------------------------------------------------------------

    [Fact]
    public async Task A_package_asks_the_cores_visibility_rule_author_or_approver_who_sees_every_row_and_an_unknown_id_is_hidden()
    {
        await using var shop = new Shop(extra: s => s.AddVetoablePackage(new FakePackage(1)).AddVetoableVisibility(), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));
        shop.Auth.Rights.Add("lessons.manage");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add", new { id = 1, text = "x" }), Jordan, InitiatorKind.Human);
        using var scope = shop.Services.CreateScope();
        var visibility = scope.ServiceProvider.GetRequiredService<IVetoableVisibility>();
        Assert.True(await visibility.MaySeeAsync(Jordan, cs.Id)); // the author
        Assert.True(await visibility.MaySeeAsync(Priya, cs.Id)); // may approve
        Assert.False(await visibility.MaySeeAsync(Principal.Human("nobody").Via(Principal.Agent("agent:mcp")), cs.Id)); // not a person's own
        shop.Auth.RightResources["priya"] = ["elsewhere"];
        Assert.False(await visibility.MaySeeAsync(Priya, cs.Id)); // cannot approve: cannot see
        shop.Auth.RightResources.Clear();
        shop.Auth.Hidden.Add("priya:FakeNote"); // the rule of the card: the same answer as PeopleView's
        Assert.Equal(await PeopleView.MaySeeAsync(shop.Auth, Priya, cs, default, shop.Vetoable), await visibility.MaySeeAsync(Priya, cs.Id));
        Assert.False(await visibility.MaySeeAsync(Priya, Guid.NewGuid())); // unknown: the same as hidden
        var many = await visibility.VisibleAsync(Priya, [cs.Id, Guid.NewGuid()]);
        Assert.Equal(await visibility.MaySeeAsync(Priya, cs.Id) ? [cs.Id] : [], many);
    }

    // ---- 19: the rows of a change are read by the right for its resource -----------------------------------------------

    [Fact]
    public async Task The_card_of_a_change_about_another_resource_hides_its_rows_and_offers_no_approval()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.RightResources["jordan"] = ["orders.hold", "orders.refund"];
        shop.Auth.RightResources["priya"] = ["orders.hold"];
        var hold = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.about", new { id = 1, topic = "orders.hold", text = "a" }), Jordan, InitiatorKind.Human);
        var refund = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.about", new { id = 2, topic = "orders.refund", text = "b" }), Jordan, InitiatorKind.Human);
        var mine = await Card(shop, Priya, hold);
        Assert.False(mine.HasChangesYouCannotSee);
        Assert.True(mine.CanApprove);
        var notMine = await Card(shop, Priya, refund);
        Assert.True(notMine.HasChangesYouCannotSee); // the right is for holds
        Assert.Empty(notMine.Changes);
        Assert.False(notMine.CanApprove);
    }

    // ---- 6 and 7 over HTTP ---------------------------------------------------------------------------------------------

    private sealed class Package : IVetoablePackage
    {
        public string PackageId => "fake";
        public string Name => "Fake";
        public string Version => "1";
        public IReadOnlyList<string> Features => [];
    }

    private sealed class Endpoints : IVetoableEndpoints
    {
        public string PackageId => "fake";
        public void Map(RouteGroupBuilder group)
        {
            group.MapGet("who", (HttpContext http) => Results.Json(new { id = VetoablePackageHttp.Person(http)?.Id }));
            group.MapGet("missing", IResult () => throw new VetoableNotFoundException("There is no such lesson."));
            group.MapGet("taken", IResult () => throw new VetoableConflictException("Someone switched it off first."));
            group.MapGet("moved", IResult () => throw new VetoablePreconditionFailedException("It changed."));
            group.MapGet("by-hand", (HttpContext http) => VetoablePackageHttp.Problem(http, StatusCodes.Status422UnprocessableEntity, "Too long."));
            group.MapPost("lesson", (HttpContext http) =>
            {
                VetoablePackageHttp.IfMatch(http, currentVersion: 4);
                VetoablePackageHttp.ETag(http, 5);
                return Results.Json(new { done = true });
            });
        }
    }

    private sealed class Section(string resource = "fake-console.js", System.Reflection.Assembly? assembly = null, string id = "lessons") : IVetoableConsoleExtension
    {
        public string Id => id;
        public string Title => "Lessons";
        public string Element => "fake-page";
        public System.Reflection.Assembly? ScriptAssembly => assembly ?? typeof(PackageGapTests).Assembly;
        public string? ScriptResource => resource;
    }

    private static WebShop Web() => new(b =>
    {
        b.Services.AddVetoablePackage(new Package());
        b.Services.AddVetoableEndpoints(new Endpoints());
        b.Services.AddVetoableConsoleExtension(new Section());
    }, map: app => app.MapVetoablePackages());

    [Fact]
    public async Task A_packages_endpoint_gets_the_person_and_the_cores_problem_shape_for_404_409_412_422_and_the_if_match_check()
    {
        await using var shop = Web();
        var http = shop.Http(shop.Token("priya"));
        Assert.Equal("priya", (await http.Send(HttpMethod.Get, "/vetoable/fake/who")).Body.GetProperty("id").GetString());
        foreach (var (path, status, code, detail) in new[]
                 {
                     ("missing", 404, "not-found", "There is no such lesson."), ("taken", 409, "conflict", "Someone switched it off first."),
                     ("moved", 412, "version-mismatch", "It changed."), ("by-hand", 422, "refused", "Too long."),
                 })
        {
            var (got, problem, _) = await http.Send(HttpMethod.Get, "/vetoable/fake/" + path);
            Assert.Equal(status, got);
            Assert.Equal((code, detail, status), (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString(), problem.GetProperty("status").GetInt32()));
            Assert.True(problem.TryGetProperty("traceId", out _)); // the same shape as the core's own problems
        }
        Assert.Equal(200, (await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { })).Status); // no If-Match: unconditional
        var ok = await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { }, ifMatch: "\"v4\"");
        Assert.Equal((200, "\"v5\""), (ok.Status, ok.ETag));
        Assert.Equal(200, (await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { }, ifMatch: "*")).Status);
        var stale = await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { }, ifMatch: "\"v3\"");
        Assert.Equal((412, "version-mismatch"), (stale.Status, stale.Body.GetProperty("code").GetString()));
        Assert.Equal(400, (await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { }, ifMatch: "W/\"v4\"")).Status);
        Assert.Equal(400, (await http.Send(HttpMethod.Post, "/vetoable/fake/lesson", new { }, ifMatch: "garbage")).Status);
    }

    [Fact]
    public void The_person_accessor_has_a_name_that_says_what_it_is_and_the_old_one_still_answers_the_same()
    {
        var user = new System.Security.Claims.ClaimsPrincipal();
        Assert.Equal(ChangeSetEventStream.Person(user), VetoablePackageHttp.Person(new DefaultHttpContext { User = user })); // both null: nobody signed in
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];

    [Fact]
    public async Task An_embedded_script_is_served_next_to_the_cores_files_to_anyone_cached_by_its_hash_and_meta_points_to_it()
    {
        await using var shop = Web();
        var script = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("extensions").EnumerateArray().Single().GetProperty("script").GetString()!;
        var expected = typeof(PackageGapTests).Assembly.GetManifestResourceStream("fake-console.js")!;
        using var copy = new MemoryStream();
        expected.CopyTo(copy);
        Assert.Equal($"/vetoable/ui/ext/lessons/{Hash(copy.ToArray())}/module.js", script);

        using var anonymous = shop.Http(null); // a bearer-only host: no cookie, no token, and it still loads (it is code, not data)
        using var res = await anonymous.GetAsync(script);
        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal("text/javascript; charset=utf-8", res.Content.Headers.ContentType!.ToString());
        Assert.Equal(copy.ToArray(), await res.Content.ReadAsByteArrayAsync());
        Assert.Equal("public, max-age=31536000, immutable", res.Headers.CacheControl!.ToString());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("*", res.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var etag = res.Headers.ETag!.ToString();

        using var again = new HttpRequestMessage(HttpMethod.Get, script);
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        Assert.Equal(304, (int)(await anonymous.SendAsync(again)).StatusCode);

        using var plain = await anonymous.GetAsync("/vetoable/ui/ext/lessons/module.js"); // the revalidated address
        Assert.Equal((200, "no-cache"), ((int)plain.StatusCode, plain.Headers.CacheControl!.ToString()));
    }

    [Theory]
    [InlineData("/vetoable/ui/ext/lessons/0000000000000000/module.js")] // not its hash
    [InlineData("/vetoable/ui/ext/other/module.js")] // not a registered section
    [InlineData("/vetoable/ui/ext/lessons/..%2f..%2fmeta")]
    [InlineData("/vetoable/ui/ext/lessons/%2e%2e/%2e%2e/meta")]
    [InlineData("/vetoable/ui/ext/lessons/module.js/../../../../etc/passwd")]
    [InlineData("/vetoable/ui/ext/lessons/other.js")] // a request names no file
    public async Task A_request_cannot_name_another_file_or_another_section(string path)
    {
        await using var shop = Web();
        using var res = await shop.Http(null).GetAsync(path);
        Assert.NotEqual(200, (int)res.StatusCode);
        Assert.DoesNotContain("fake console", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Registration_refuses_a_script_resource_that_is_missing_not_a_script_or_half_given()
    {
        Assert.Contains("no embedded resource", Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("nope.js"))).Message);
        Assert.Contains("must be a .js file", Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section("not-a-script.txt"))).Message);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddVetoableConsoleExtension(new Section(null!)));
        new ServiceCollection().AddVetoableConsoleExtension(new Section()); // the one that is there
    }
}
