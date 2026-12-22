using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0026: the trial mark over HTTP, named rights, and what /meta says about installed packages. The package is test code.</summary>
public class TrialAndPackageTests
{
    private const string P = "/vetoable/changesets";

    private sealed class TestPackage : IVetoablePackage, IAuditWords
    {
        public string PackageId => "fake";
        public string Name => "Fake package";
        public string Version => "1.2.3";
        public IReadOnlyList<string> Features => ["notes"];
        public IReadOnlyList<string> Rights => ["lessons.manage", "learning.switch"];
        public string? Sentence(string auditEvent, string payloadJson) => auditEvent == "fake.LessonSwitchedOff" ? "A lesson was switched off." : null;
    }

    private static readonly object Refund = new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "damaged" } };
    private static readonly object TrialRefund = new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 20m, reason = "rehearsal" }, trial = true };

    private static Task<(int Status, JsonElement Body, string? ETag)> Send(WebShop shop, string who, HttpMethod m, string path, object? body = null) => shop.Http(shop.Token(who)).Send(m, path, body);

    [Fact]
    public async Task A_trial_suggestion_needs_the_named_right_is_marked_everywhere_and_is_never_applied()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:Rights:trial.create"] = "jordan");
        Assert.Equal(403, (await Send(shop, "marcus", HttpMethod.Post, P, TrialRefund)).Status); // not on the list
        var (status, card, _) = await Send(shop, "jordan", HttpMethod.Post, P, TrialRefund);
        Assert.Equal(201, status);
        Assert.True(card.GetProperty("isTrial").GetBoolean());
        Assert.Equal("Trial: nothing will be applied.", card.GetProperty("trialNote").GetProperty("text").GetString());
        Assert.False((await Send(shop, "jordan", HttpMethod.Post, P, Refund)).Body.GetProperty("isTrial").GetBoolean()); // an ordinary one is not marked

        var id = card.GetProperty("id").GetGuid();
        await Send(shop, "priya", HttpMethod.Post, $"{P}/{id}/approve");
        var approved = (await Send(shop, "marcus", HttpMethod.Post, $"{P}/{id}/approve")).Body;
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.False(approved.GetProperty("canApply").GetBoolean());
        Assert.False(approved.GetProperty("appliesOnApprove").GetBoolean());
        Assert.Equal(422, (await Send(shop, "marcus", HttpMethod.Post, $"{P}/{id}/apply")).Status);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded)); // no data changed
        // The list marks it too.
        var listed = (await Send(shop, "priya", HttpMethod.Get, P)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.True(listed.GetProperty("isTrial").GetBoolean());
    }

    [Fact]
    public async Task The_review_record_says_whether_it_counts_trial_suggestions()
    {
        await using var shop = new WebShop(b => b.Configuration["Vetoable:ReviewRecordViewers"] = "priya");
        Assert.False((await Send(shop, "priya", HttpMethod.Get, "/vetoable/review-record")).Body.GetProperty("includesTrial").GetBoolean());
        Assert.True((await Send(shop, "priya", HttpMethod.Get, "/vetoable/review-record?includeTrial=true")).Body.GetProperty("includesTrial").GetBoolean());
    }

    [Fact]
    public async Task Meta_lists_the_installed_packages_and_my_named_rights_which_are_false_until_the_host_says_who()
    {
        await using var shop = new WebShop(b =>
        {
            b.Services.AddVetoablePackage(new TestPackage());
            b.Configuration["Vetoable:Rights:lessons.manage"] = "priya";
            b.Configuration["Vetoable:Rights:learning.switch"] = "priya";
            b.Services.AddAuthorization(o => o.AddPolicy("vetoable:learning.switch", p => p.RequireRole("lead"))); // the host's policy wins over the list
        });
        shop.Users.Roles["nora"] = ["lead"];
        var meta = (await Send(shop, "priya", HttpMethod.Get, "/vetoable/meta")).Body;
        Assert.Equal(1, meta.GetProperty("seam").GetInt32());
        var package = meta.GetProperty("packages").EnumerateArray().Single();
        Assert.Equal(("fake", "Fake package", "1.2.3"), (package.GetProperty("id").GetString(), package.GetProperty("name").GetString(), package.GetProperty("version").GetString()));
        Assert.Equal(["notes"], package.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        var rights = meta.GetProperty("can").GetProperty("rights");
        Assert.True(rights.GetProperty("lessons.manage").GetBoolean());
        Assert.False(rights.GetProperty("learning.switch").GetBoolean()); // the policy needs the role
        Assert.False(rights.GetProperty("trial.create").GetBoolean());
        Assert.True((await Send(shop, "nora", HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("can").GetProperty("rights").GetProperty("learning.switch").GetBoolean());
        Assert.False((await Send(shop, "marcus", HttpMethod.Get, "/vetoable/meta")).Body.GetProperty("can").GetProperty("rights").GetProperty("lessons.manage").GetBoolean());

        // An agent never holds a right, whoever it acts for.
        var auth = shop.Services.GetRequiredService<IVetoableAuthorizer>();
        Assert.True(await auth.CanAsync(Principal.Human("priya"), "lessons.manage", null, default));
        Assert.False(await auth.CanAsync(Principal.Human("priya").Via(Principal.Agent("agent:assistant")), "lessons.manage", null, default));
        Assert.False(await auth.CanAsync(Principal.Agent("agent:assistant"), "lessons.manage", null, default));
        Assert.False(await auth.CanAsync(Principal.Human("priya"), "not a right", null, default)); // a name that is no right
    }

    [Fact]
    public async Task A_package_entry_shows_with_the_packages_sentence_and_the_event_name_stays_when_the_package_is_gone()
    {
        await using var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:Auditors"] = "priya";
            var package = new TestPackage();
            b.Services.AddVetoablePackage(package);
            b.Services.AddSingleton<IAuditWords>(package);
        });
        var subject = Guid.NewGuid();
        using (var scope = shop.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IVetoableDb>().Context;
            await shop.Services.GetRequiredService<IVetoableAuditLog>().AppendAsync(db, new PackageAuditDraft(subject, "fake.LessonSwitchedOff", "priya", "{}"));
            await shop.Services.GetRequiredService<IVetoableAuditLog>().AppendAsync(db, new PackageAuditDraft(subject, "fake.Other", "priya", "{}"));
        }
        var items = (await Send(shop, "priya", HttpMethod.Get, "/vetoable/audit")).Body.GetProperty("items").EnumerateArray().Where(e => e.GetProperty("event").GetString()!.StartsWith("fake.")).ToList();
        Assert.Equal("A lesson was switched off.", items[0].GetProperty("sentence").GetString());
        Assert.Equal("Fake package", items[0].GetProperty("package").GetString()); // a reader sees who wrote the words
        Assert.Equal("Fake package", items[1].GetProperty("package").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("sentence").ValueKind); // the package gave no words: the window shows the event name
        Assert.True((await Send(shop, "priya", HttpMethod.Get, "/vetoable/audit/verify")).Body.GetProperty("intact").GetBoolean());
    }

    [Fact]
    public async Task Every_first_segment_of_the_cores_real_routes_is_a_reserved_package_id()
    {
        await using var shop = new WebShop();
        var segments = shop.App.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(d => d.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "")
            .Where(t => t.StartsWith("/vetoable/", StringComparison.Ordinal)).Select(t => t.Split('/')[2]).Where(t => !t.StartsWith('{')).Distinct().ToList();
        Assert.NotEmpty(segments);
        Assert.All(segments, segment => Assert.Contains(segment, VetoablePackageRules.ReservedIds));
    }
}
