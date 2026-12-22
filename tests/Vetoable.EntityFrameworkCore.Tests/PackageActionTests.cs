using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests.OnSqlite;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0026 point 6: an action of a package is people's only, decided by its named right, and no agent's tool. The package is test code.</summary>
public class PackageActionTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");

    private static Shop Make(Action<VetoableBuilder>? more = null, Action<DbContextOptionsBuilder>? use = null, bool seed = true, bool withPackage = true) =>
        new(useDatabase: use, seed: seed, extra: s => { if (withPackage) s.AddVetoablePackage(new FakePackage(1)); },
            configureVetoable: v => { if (withPackage) v.AddPackageActions<FakeActions>("fake"); v.AddAgentProfile("agent:notes", ["fake.notes.add", "orders.hold"]); more?.Invoke(v); });

    private static ActionCall Add(Shop shop, int id = 1) => shop.Actions.Call("fake.notes.add", new { id, text = "n" + id });

    [Fact]
    public async Task Propose_and_approve_are_decided_by_the_named_right_not_by_the_hosts_own_questions()
    {
        await using var shop = Make();
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human)); // no right yet
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.Revoked.Add("nobody"); // the host's own CanProposeAsync and CanApproveAsync are not asked for it:
        shop.Auth.NoApprove.Add("priya"); // priya may not approve by the host's rule, and does by the right
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        shop.Auth.Rights.Clear();
        var second = shop.Auth.Rights; second.Add("lessons.manage");
        var again = await shop.Vetoable.ProposeAsync(Add(shop, 2), Jordan, InitiatorKind.Human);
        second.Clear(); // the right goes away before the decision: no approval
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(again.Id, Marcus));
    }

    [Fact]
    public async Task An_agent_may_never_propose_it_alone_or_for_a_person_with_the_right_and_it_is_not_in_the_model()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        var agent = Principal.Agent("agent:notes");
        var ex = await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), agent, InitiatorKind.Agent));
        Assert.Contains("people only", ex.Message);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ProposeAsync(Add(shop), Jordan.Via(agent), InitiatorKind.Agent));
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.PreviewAsync(Add(shop), Jordan.Via(agent)));
        // Though the agent's profile names it, it is not in what describe_model says (and so no tool: see the MCP tests).
        var model = shop.Services.GetRequiredService<SemanticModel>();
        Assert.Null(model.Action("fake.notes.add"));
        Assert.True(shop.Actions.IsPackageAction("fake.notes.add"));
        Assert.False(shop.Actions.IsPackageAction("orders.hold"));
        Assert.Empty(await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default)); // nothing was made
    }

    [Fact]
    public async Task With_no_profiles_declared_the_default_profile_leaves_package_actions_out()
    {
        await using var shop = new Shop(extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));
        var registry = shop.Actions;
        Assert.Contains(registry.Actions, a => a.Name == "fake.notes.add");
        var profiles = shop.Services.GetRequiredService<AgentProfiles>();
        Assert.False(profiles.Find("agent:mcp")?.AllowsAction("fake.notes.add") ?? false);
    }

    [Fact]
    public async Task A_package_action_is_left_out_of_the_review_record()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        var rows = await ReviewRecord.ReadAsync(shop.Services.GetRequiredService<IChangeSetStore>(), new ReviewRecordQuery(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), IncludeTrial: true), default);
        Assert.DoesNotContain(rows, r => r.Action == "fake.notes.add");
    }

    [Fact]
    public void Registration_refuses_a_name_outside_the_package_and_an_action_without_its_right()
    {
        Assert.Contains("must be named 'other.<name>'", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([], null, [(typeof(FakeActions), "other")])).Message);
        Assert.Contains("needs [ActionRight", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([], null, [(typeof(NoRight), "fake")])).Message);
        Assert.Contains("not a named right", Assert.Throws<InvalidOperationException>(() => new ActionRegistry([], null, [(typeof(BadRight), "fake")])).Message);
        Assert.Throws<InvalidOperationException>(() => new VetoableBuilder().AddPackageActions<FakeActions>("Not Valid"));
    }

    public sealed class NoRight { [AgentAction("fake.x")] public Task X() => Task.CompletedTask; }
    public sealed class BadRight { [AgentAction("fake.y"), ActionRight("nodot")] public Task Y() => Task.CompletedTask; }

    [Fact]
    public async Task When_its_package_is_removed_a_waiting_suggestion_still_shows_can_be_rejected_or_withdrawn_and_refuses_approval_in_plain_words()
    {
        var use = new Databases().Fresh(Provider.Sqlite);
        await using var first = Make(use: use);
        first.Auth.Rights.Add("lessons.manage");
        var toReject = await first.Vetoable.ProposeAsync(Add(first, 1), Jordan, InitiatorKind.Human);
        var toWithdraw = await first.Vetoable.ProposeAsync(Add(first, 2), Jordan, InitiatorKind.Human);
        var toApprove = await first.Vetoable.ProposeAsync(Add(first, 3), Jordan, InitiatorKind.Human);

        await using var without = Make(use: use, seed: false, withPackage: false); // the package is gone
        var ex = await Assert.ThrowsAsync<VetoableException>(() => without.Vetoable.ApproveAsync(toApprove.Id, Priya));
        Assert.Contains("no longer installed", ex.Message);
        Assert.Equal(ChangeSetStatus.Rejected, (await without.Vetoable.RejectAsync(toReject.Id, Priya, "gone")).Status);
        Assert.Equal(ChangeSetStatus.Withdrawn, (await without.Vetoable.WithdrawAsync(toWithdraw.Id, Jordan)).Status);
        Assert.Empty(first.Query(db => db.Set<FakeNote>().ToList())); // nothing was written
        var still = (await without.Services.GetRequiredService<IChangeSetStore>().GetAsync(toApprove.Id, default))!;
        Assert.Equal(ChangeSetStatus.Pending, still.Status); // it waits, and expires like any other
    }

    [Fact]
    public async Task A_trial_suggestion_cannot_be_taken_back_because_it_was_never_applied()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "rehearsal" }), Jordan, InitiatorKind.Human, options: new ProposeOptions { IsTrial = true });
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var ex = await Assert.ThrowsAsync<VetoableException>(() => shop.Vetoable.ProposeRevertAsync(cs.Id, Priya));
        Assert.Equal("A trial suggestion is never applied, so there is nothing to take back.", ex.Message);
        var all = await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync(Enum.GetValues<ChangeSetStatus>(), 10, default);
        Assert.Single(all); // no take-back was made, trial or not
    }

    [Fact]
    public async Task A_host_that_has_never_heard_of_a_package_entity_still_lets_the_named_right_approve_and_read_and_the_apps_own_entities_stay_as_they_were()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.Hidden.Add("priya:FakeNote"); // the host's CanReadAsync says no to the package's entity, as a host with no policy for it would
        shop.Auth.Hidden.Add("priya:Order");
        var cs = await shop.Vetoable.ProposeAsync(Add(shop), Jordan, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status); // the right covers reading the package's own rows

        var map = shop.Services.GetRequiredService<IPackageEntityMap>();
        Assert.Equal(["lessons.manage"], map.RightsOf("FakeNote"));
        Assert.Null(map.RightsOf("Order")); // an app entity is not a package's
        var reads = PackageAwareAuthorizer.Wrap(shop.Auth, map);
        Assert.True(await reads.CanReadAsync(Priya, "FakeNote", default));
        Assert.False(await reads.CanReadAsync(Priya, "Order", default)); // never widens the app's own entities: the host said no
        Assert.False(await reads.CanReadAsync(Priya.Via(Principal.Agent("agent:notes")), "FakeNote", default)); // and an agent never reads a package's rows
        Assert.False(await reads.CanReadAsync(Principal.Agent("agent:notes"), "FakeNote", default));
        shop.Auth.Rights.Clear();
        Assert.False(await reads.CanReadAsync(Priya, "FakeNote", default)); // no right, no rows

        // An app action on a hidden entity is still not approved by someone who may not read it.
        shop.Auth.Rights.Add("lessons.manage");
        var hold = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => shop.Vetoable.ApproveAsync(hold.Id, Priya));
    }

    [Fact]
    public void The_package_aware_authorizer_forwards_every_method_of_the_authorizer_so_a_host_answer_is_never_lost_to_a_default()
    {
        var declared = typeof(PackageAwareAuthorizer).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly).Select(m => m.Name).ToHashSet();
        foreach (var method in typeof(IVetoableAuthorizer).GetMethods())
            Assert.Contains(method.Name, declared);
    }

    [Fact]
    public async Task A_package_registers_its_actions_in_one_call_before_or_after_AddVetoable()
    {
        foreach (var packageFirst in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddDbContext<ShopDb>(o => o.UseSqlite("DataSource=:memory:"));
            services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
            if (packageFirst) services.AddVetoablePackage(new FakePackage(1)); // the package's own call: no AddPackageActions anywhere
            services.AddVetoable<ShopDb>(v => v.AddActions<OrderService>());
            if (!packageFirst) services.AddVetoablePackage(new FakePackage(1));
            await using var sp = services.BuildServiceProvider();
            var registry = sp.GetRequiredService<ActionRegistry>();
            Assert.True(registry.IsPackageAction("fake.notes.add"), $"package first: {packageFirst}");
            Assert.False(registry.IsPackageAction("refunds.issue"));
            var found = sp.GetRequiredService<IActionCatalog>().Find("fake.notes.add")!;
            Assert.Equal(("fake", "lessons.manage"), (found.PackageId, found.Right));
            Assert.Same(registry, sp.GetRequiredService<IActionCatalog>());
            // And declaring it twice (the package's call and an explicit AddPackageActions) is one action, not a clash.
        }
        var twice = new ServiceCollection();
        twice.AddDbContext<ShopDb>(o => o.UseSqlite("DataSource=:memory:"));
        twice.AddVetoablePackage(new FakePackage(1));
        twice.AddVetoable<ShopDb>(v => v.AddPackageActions<FakeActions>("fake"));
        await using var both = twice.BuildServiceProvider();
        Assert.Single(both.GetRequiredService<ActionRegistry>().Actions, a => a.Name == "fake.notes.add");
    }
}
