using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0006, the follow-up to the row-scope read review: approving uses the rule reading uses (rows a change creates count too),
/// through the service itself; and a host with row scopes and no data protection is told once at startup about its list cursors.
/// </summary>
public class RowScopeApproveTests
{
    private static WebShop Shop(Action<IServiceCollection>? more = null) => new(b =>
    {
        b.Services.AddScoped<Creators>();
        b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.ProposeAction("orders.open"), p => p.RequireRole("support")));
        more?.Invoke(b.Services);
    }, v => v.AddActions<Creators>().AddRowScope<Order>(p => p.Id switch { "priya" => o => o.Region == "ON", _ => o => true }));

    [Fact]
    public async Task The_service_refuses_an_approval_of_a_suggestion_that_only_creates_rows_outside_the_approvers_scope()
    {
        await using var shop = Shop();
        var service = shop.Services.GetRequiredService<ChangeSetService>();
        var registry = shop.Services.GetRequiredService<ActionRegistry>();
        var (jordan, priya, marcus) = (Principal.Human("jordan"), Principal.Human("priya"), Principal.Human("marcus"));
        var outside = await service.ProposeAsync(registry.Call("orders.open", new { orderId = 3000, region = "QC" }), jordan, InitiatorKind.Human);
        Assert.All(outside.Diff.Changes, c => Assert.Equal(ChangeKind.Added, c.Kind)); // nothing but a new row: the old check looked only at changed and deleted rows

        Assert.False(await service.SeesEveryRowAsync(priya, outside));
        var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(outside.Id, priya)); // before: accepted
        Assert.Contains("cannot see every row", refused.Message);
        Assert.Empty((await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(outside.Id, default))!.Approvals);
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApproveAsync(outside.Id, marcus)).Status); // someone who sees it may

        var inside = await service.ProposeAsync(registry.Call("orders.open", new { orderId = 3001, region = "ON" }), jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Approved, (await service.ApproveAsync(inside.Id, priya)).Status); // the control: a create inside her scope
    }

    [Fact]
    public async Task With_row_scopes_and_no_data_protection_the_app_says_once_that_list_cursors_cannot_be_sealed()
    {
        await using var bare = Shop(s => s.RemoveAll<IDataProtectionProvider>());
        Assert.Single(bare.Services.GetRequiredService<VetoableHealth>().Warnings, w => w == ChangeSetList.NoDataProtectionWarning);
        Assert.Contains("AddDataProtection", ChangeSetList.NoDataProtectionWarning);

        await using var sealing = Shop(s => s.AddDataProtection());
        Assert.DoesNotContain(ChangeSetList.NoDataProtectionWarning, sealing.Services.GetRequiredService<VetoableHealth>().Warnings);
        await using var noScopes = new WebShop(b => b.Services.RemoveAll<IDataProtectionProvider>());
        Assert.DoesNotContain(ChangeSetList.NoDataProtectionWarning, noScopes.Services.GetRequiredService<VetoableHealth>().Warnings); // nothing is ever hidden there
    }
}
