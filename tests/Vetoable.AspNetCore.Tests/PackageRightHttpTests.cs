using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0026 point 29: on a deny-by-default host with only the policy of the named right, a package action goes from propose to Applied over HTTP.</summary>
public class PackageRightHttpTests
{
    private const string P = "/vetoable/changesets";

    private static WebShop Shop(bool withPolicy = true)
    {
        var shop = new WebShop(b =>
        {
            b.Services.AddVetoablePackage(new FakePackage(1));
            // The only policy of the host about this package: the named right. No vetoable:propose, no vetoable:approve for it.
            if (withPolicy) b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Right("lessons.manage"), p => p.RequireRole("writer")));
        }, v => v.AddPackageActions<FakeActions>("fake"));
        shop.Users.Roles["sam"] = ["writer"];
        shop.Users.Roles["priya"] = ["writer"];
        return shop;
    }

    [Fact]
    public async Task Propose_approve_and_apply_pass_with_only_the_named_right_policy_and_a_deny_by_default_host()
    {
        await using var shop = Shop();
        var (status, body, _) = await shop.Http(shop.Token("sam")).Send(HttpMethod.Post, P, new { action = "fake.notes.add", arguments = new { id = 1, text = "x" } });
        Assert.True(status == 201, body.GetRawText());
        var id = body.GetProperty("id").GetGuid();
        var approve = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/approve", new { });
        Assert.True(approve.Status == 200, approve.Body.GetRawText());
        var apply = await shop.Http(shop.Token("priya")).Send(HttpMethod.Post, $"{P}/{id}/apply", new { });
        Assert.True(apply.Status == 200, apply.Body.GetRawText());
        Assert.Equal("Applied", apply.Body.GetProperty("status").GetString()); // before: Failed, the host was asked about an action it has never heard of
        Assert.Equal("x", shop.Query(db => db.Set<FakeNote>().Single().Text));
    }

    [Fact]
    public async Task Without_the_named_right_nothing_passes_even_though_the_host_has_policies_for_its_own_actions()
    {
        await using var shop = Shop(withPolicy: false);
        var (status, _, _) = await shop.Http(shop.Token("sam")).Send(HttpMethod.Post, P, new { action = "fake.notes.add", arguments = new { id = 1, text = "x" } });
        Assert.True(status is 403 or 404, status.ToString());
    }
}
