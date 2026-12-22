using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>Sprint 3 closing recheck: PeopleView author kind (E2) and the undo button's right (E7).</summary>
public class S3RecheckPeopleViewTests : IAsyncLifetime
{
    private readonly Shop _shop = new(autoApply: true);
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _shop.DisposeAsync();

    [Fact]
    public async Task A_person_whose_id_equals_an_agents_does_not_see_what_the_agent_made_alone()
    {
        var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }),
            Principal.Agent("agent:refunds"), InitiatorKind.Agent);
        _shop.Auth.NoApprove.Add("agent:refunds");
        Assert.False(await PeopleView.MaySeeAsync(_shop.Auth, Principal.Human("agent:refunds"), cs, default, _shop.Vetoable));
        Assert.True(await PeopleView.MaySeeAsync(_shop.Auth, Principal.Human("priya"), cs, default, _shop.Vetoable));
    }

    [Fact]
    public async Task Undo_is_offered_only_to_people_who_may_approve_the_change()
    {
        var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }), Principal.Human("jordan"), InitiatorKind.Human);
        var applied = await _shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.True((await PeopleView.ShowAsync(_shop.Auth, Principal.Human("priya"), applied, default, _shop.Vetoable)).CanRevert);
        _shop.Auth.NoApprove.Add("jordan"); // the author sees it but may not take it back
        Assert.False((await PeopleView.ShowAsync(_shop.Auth, Principal.Human("jordan"), applied, default, _shop.Vetoable)).CanRevert);
    }
}

public sealed class S3rFinanceAuth : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(
        cs.Action.ActionName == BuiltInActionNames.UpdateFields ? p.Id is "fin1" or "fin2" : p.Id is "mgr1");
}

/// <summary>PeopleView decides with the service's rule: a revert is the right over the original (S3-1).</summary>
public class S3RecheckRevertViewTests : IAsyncLifetime
{
    private readonly S3rFinanceAuth _auth = new();
    private readonly Shop _shop;
    public S3RecheckRevertViewTests() => _shop = new Shop(true, extra: s => Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.Replace(s,
        Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Singleton<IVetoableAuthorizer>(_auth)));
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _shop.DisposeAsync();

    [Fact]
    public async Task A_revert_is_shown_for_decision_to_people_with_the_right_over_the_original()
    {
        var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call(BuiltInActionNames.UpdateFields,
            new { entity = "Order", key = "1048", fields = new { Status = "Lost" } }), Principal.Human("jordan"), InitiatorKind.Human);
        await _shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("fin1"));
        var revert = await _shop.Vetoable.ProposeRevertAsync(cs.Id, Principal.Human("fin2"));
        Assert.True((await PeopleView.ShowAsync(_auth, Principal.Human("fin1"), revert, default, _shop.Vetoable)).CanApprove);
        Assert.False(await PeopleView.MaySeeAsync(_auth, Principal.Human("mgr1"), revert, default, _shop.Vetoable));
    }
}
