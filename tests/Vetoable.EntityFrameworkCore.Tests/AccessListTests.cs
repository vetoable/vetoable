using Microsoft.Extensions.Configuration;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0016 §3: the one line's authorizer opens the closed rights only to the people on their lists, acting alone.</summary>
public class AccessListTests
{
    private static DefaultVetoableAuthorizer With(params (string Key, string Value)[] settings) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build());

    [Fact]
    public async Task Auditors_are_the_people_on_the_list_and_nobody_without_one()
    {
        var auth = With(("Vetoable:Auditors", "alex, dana"));
        Assert.True(await auth.CanReadAuditAsync(Principal.Human("alex"), default));
        Assert.True(await auth.CanReadAuditAsync(Principal.Human("dana"), default));
        Assert.False(await auth.CanReadAuditAsync(Principal.Human("priya"), default));
        Assert.False(await auth.CanReadAuditAsync(Principal.Human("alex").Via(Principal.Agent("agent:x")), default)); // never through an agent
        Assert.False(await auth.CanReadAuditAsync(Principal.Agent("alex"), default));
        Assert.False(await With().CanReadAuditAsync(Principal.Human("alex"), default)); // no list: closed
    }

    [Fact]
    public async Task Agent_operators_are_the_people_on_their_list_and_nobody_without_one()
    {
        var auth = With(("Vetoable:AgentOperators", "nora"), ("Vetoable:Auditors", "alex"));
        Assert.True(await auth.CanViewAgentRunsAsync(Principal.Human("nora"), default));
        Assert.False(await auth.CanViewAgentRunsAsync(Principal.Human("alex"), default)); // another list
        Assert.False(await auth.CanViewAgentRunsAsync(Principal.Human("nora").Via(Principal.Agent("agent:x")), default));
        Assert.False(await With().CanViewAgentRunsAsync(Principal.Human("nora"), default));
    }

    [Fact]
    public async Task Review_record_viewers_are_the_people_on_their_list_and_nobody_without_one()
    {
        var auth = With(("Vetoable:ReviewRecordViewers", "nora"), ("Vetoable:AgentOperators", "alex"));
        Assert.True(await auth.CanViewReviewRecordAsync(Principal.Human("nora"), default));
        Assert.False(await auth.CanViewReviewRecordAsync(Principal.Human("alex"), default)); // another list
        Assert.False(await auth.CanViewReviewRecordAsync(Principal.Human("nora").Via(Principal.Agent("agent:x")), default));
        Assert.False(await auth.CanViewReviewRecordAsync(Principal.Agent("nora"), default));
        Assert.False(await With().CanViewReviewRecordAsync(Principal.Human("nora"), default));
    }

    [Fact]
    public async Task Settings_viewers_are_the_people_on_their_list_and_admins_and_nobody_without_either()
    {
        var auth = With(("Vetoable:SettingsViewers", "nora"), ("Vetoable:Admins", "marcus"), ("Vetoable:Auditors", "jordan"), ("Vetoable:Approvers", "priya"));
        Assert.True(await auth.CanViewSettingsAsync(Principal.Human("nora"), default));
        Assert.True(await auth.CanViewSettingsAsync(Principal.Human("marcus"), default)); // who may administer may view the settings (ADR 0030 §2)
        Assert.False(await auth.CanViewSettingsAsync(Principal.Human("jordan"), default)); // another list
        Assert.False(await auth.CanViewSettingsAsync(Principal.Human("priya"), default)); // approving is not viewing the settings
        foreach (var who in new[] { "nora", "marcus" })
        {
            Assert.False(await auth.CanViewSettingsAsync(Principal.Human(who).Via(Principal.Agent("agent:x")), default)); // never through an agent
            Assert.False(await auth.CanViewSettingsAsync(Principal.Agent(who), default));
            Assert.False(await auth.CanViewSettingsAsync(Principal.Customer(who), default)); // a customer with a listed id is still a customer
        }
        Assert.False(await With().CanViewSettingsAsync(Principal.Human("nora"), default)); // no list: closed for everyone
        Assert.False(await With(("Vetoable:Approvers", "nora")).CanViewSettingsAsync(Principal.Human("nora"), default));
    }

    /// <summary>A host's own authorizer that says nothing about settings: the interface's default answers no.</summary>
    private sealed class OwnAuthorizer : IVetoableAuthorizer
    {
        public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public async Task The_settings_right_is_closed_by_default_even_for_an_admin_of_a_hosts_own_authorizer()
    {
        IVetoableAuthorizer own = new OwnAuthorizer();
        Assert.True(await own.CanAdministerAsync(Principal.Human("nora"), default));
        Assert.False(await own.CanViewSettingsAsync(Principal.Human("nora"), default));
        Assert.False(await own.CanViewSettingsAsync(Principal.Agent("agent:x"), default));
    }

    [Fact]
    public async Task Admins_are_the_people_on_their_list_and_nobody_without_one()
    {
        var auth = With(("Vetoable:Admins", "nora"), ("Vetoable:AgentOperators", "marcus"));
        Assert.True(await auth.CanAdministerAsync(Principal.Human("nora"), default));
        Assert.False(await auth.CanAdministerAsync(Principal.Human("marcus"), default));
        Assert.False(await auth.CanAdministerAsync(Principal.Human("nora").Via(Principal.Agent("agent:x")), default));
        Assert.False(await With().CanAdministerAsync(Principal.Human("nora"), default));
    }

    [Fact]
    public async Task Sensitive_readers_are_the_people_on_their_list_and_nobody_without_one()
    {
        var auth = With(("Vetoable:SensitiveReaders", "nora"), ("Vetoable:Admins", "marcus"));
        Assert.True(await auth.CanReadSensitiveAsync(Principal.Human("nora"), "Customer", "Email", default));
        Assert.False(await auth.CanReadSensitiveAsync(Principal.Human("marcus"), "Customer", "Email", default)); // another list
        Assert.False(await auth.CanReadSensitiveAsync(Principal.Human("nora").Via(Principal.Agent("agent:x")), "Customer", "Email", default));
        Assert.False(await With().CanReadSensitiveAsync(Principal.Human("nora"), "Customer", "Email", default));
        Assert.False(await ((IVetoableAuthorizer)new AllowAll()).CanReadSensitiveAsync(Principal.Human("nora"), "Customer", "Email", default)); // closed by default
    }
}

/// <summary>ADR 0016 §9 and the agents' window: the customer kind fails closed in the core; reserved agent names stop startup.</summary>
public class CustomerKindTests
{
    [Fact]
    public async Task A_customer_proposes_nothing_and_sees_only_rows_a_scope_gives_it()
    {
        await using var shop = new Shop(configureVetoable: v => v.AddRowScope<Order>(p => o => o.Customer == p.Id));
        var sam = Principal.Customer("Sam");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 1m, reason = "x" }), sam, InitiatorKind.Human));
        var query = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IVetoableQuery>(shop.Services);
        Assert.Equal([1048], (await query.QueryAsync(new QueryRequest("Order", []), sam, default)).Select(r => (int)r["Id"]!)); // his own order only
        Assert.Empty(await query.QueryAsync(new QueryRequest("TaxRate", []), sam, default)); // no scope declared: no row for a customer
        Assert.Equal(2, (await query.QueryAsync(new QueryRequest("Order", []), null, default)).Count);
    }

    [Theory]
    [InlineData("*")] [InlineData("agent:default")] [InlineData("runs")] [InlineData("chat")]
    public void A_profile_with_a_reserved_name_stops_startup(string name) =>
        Assert.Contains("keeps for itself", Assert.Throws<ArgumentException>(() => new AgentProfiles().Add(name, ["refunds.issue"])).Message);
}
