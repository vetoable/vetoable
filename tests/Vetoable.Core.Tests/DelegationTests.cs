namespace Vetoable.Core.Tests;

/// <summary>R10: an agent acting for a user never exceeds the user's rights nor its own profile. R2 with delegation.</summary>
public class DelegationTests
{
    private static readonly Principal JordanViaAgent = Harness.Jordan.Via(Harness.Agent);

    [Fact]
    public async Task Delegated_author_cannot_approve_own_change_but_another_human_can()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), JordanViaAgent, InitiatorKind.Agent);

        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(cs.Id, Harness.Jordan));
        Assert.Equal(ChangeSetStatus.Applied, (await h.Service.ApproveAsync(cs.Id, Harness.Priya)).Status);
        await InvariantChecker.AssertAllAsync(h);
    }

    [Fact]
    public async Task Agent_cannot_approve_even_on_behalf_of_a_human()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), Harness.Jordan, InitiatorKind.Human);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => h.Service.ApproveAsync(cs.Id, Harness.Priya.Via(Harness.Agent)));
    }

    [Fact]
    public async Task Agent_without_a_profile_can_do_nothing()
    {
        var h = new Harness();
        var stranger = Principal.Agent("agent:unknown");
        await Assert.ThrowsAsync<VetoableForbiddenException>(() =>
            h.Service.ProposeAsync(h.Domain.Refund(1, 10m), Harness.Jordan.Via(stranger), InitiatorKind.Agent));
        Assert.Empty(h.Store.All());
    }

    [Fact]
    public async Task Agent_cannot_use_an_action_outside_its_profile_even_if_the_user_can()
    {
        var h = new Harness();
        h.Domain.RefundSignature = "sig-v1";
        var other = new ActionCall("orders.cancel", "x", "{}");
        Assert.False(await h.Service.Permissions.CanProposeAsync(JordanViaAgent, other, default));
        Assert.True(await h.Service.Permissions.CanProposeAsync(JordanViaAgent, h.Domain.Refund(1, 1m), default));
    }

    [Fact]
    public async Task User_who_loses_the_right_before_apply_makes_it_fail_R8()
    {
        var h = new Harness(autoApply: false);
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), JordanViaAgent, InitiatorKind.Agent);
        await h.Service.ApproveAsync(cs.Id, Harness.Priya);
        h.Auth.Revoked.Add("jordan");

        Assert.Equal(ChangeSetStatus.Failed, (await h.Service.ApplyAsync(cs.Id)).Status);
        Assert.Equal(0, h.Domain.AppliedMutations);
    }

    [Fact]
    public async Task Audit_names_both_the_user_and_the_agent()
    {
        var h = new Harness();
        var cs = await h.Service.ProposeAsync(h.Domain.Refund(1, 10m, ActionCategory.Ordinary), JordanViaAgent, InitiatorKind.Agent);
        var audit = await h.Store.GetAuditAsync(default);
        Assert.Equal("jordan via agent:refunds", audit.Single(a => a.ChangeSetId == cs.Id).ActorId);
    }

    [Fact]
    public void Delegation_shape_is_enforced()
    {
        Assert.Throws<ArgumentException>(() => Harness.Jordan.Via(Harness.Priya));
        Assert.Throws<ArgumentException>(() => Harness.Agent.Via(Principal.Agent("agent:b")));
    }

    /// <summary>Property: over random worlds, effective right == user right AND agent profile, for every kind of check.</summary>
    [Theory]
    [InlineData(1)] [InlineData(7)] [InlineData(2027)]
    public async Task Effective_rights_are_always_the_intersection(int seed)
    {
        var rnd = new Random(seed);
        string[] actions = ["a1", "a2", "a3", "a4"];
        string[] entities = ["E1", "E2", "E3"];
        string[] users = ["u1", "u2", "u3"];
        string[] agents = ["g1", "g2", "g3"];

        for (var world = 0; world < 200; world++)
        {
            var host = new RandomHost(rnd, users, actions, entities);
            var profiles = new AgentProfiles();
            foreach (var g in agents.Where(_ => rnd.Next(4) > 0)) // some agents have no profile at all
                profiles.Add(g, actions.Where(_ => rnd.Next(2) == 0), rnd.Next(3) == 0 ? null : entities.Where(_ => rnd.Next(2) == 0));
            var gate = new PermissionGate(host, profiles);

            foreach (var u in users)
            foreach (var g in agents)
            {
                var p = Principal.Human(u).Via(Principal.Agent(g));
                var prof = profiles.Find(g);
                foreach (var a in actions)
                {
                    var expected = prof is not null && prof.AllowsAction(a) && host.Actions.Contains((u, a));
                    Assert.True(expected == await gate.CanProposeAsync(p, new ActionCall(a, "s", "{}"), default), $"seed={seed} world={world} {u}/{g}/{a}");
                    Assert.Equal(expected, await gate.CanUseActionAsync(p, a, default));
                }
                foreach (var e in entities)
                    Assert.Equal(prof is not null && prof.AllowsEntity(e) && host.Reads.Contains((u, e)), await gate.CanReadAsync(p, e, default));
            }
        }
    }

    private sealed class RandomHost : IVetoableAuthorizer
    {
        public HashSet<(string, string)> Actions { get; } = new();
        public HashSet<(string, string)> Reads { get; } = new();

        public RandomHost(Random rnd, string[] users, string[] actions, string[] entities)
        {
            foreach (var u in users)
            {
                foreach (var a in actions) if (rnd.Next(2) == 0) Actions.Add((u, a));
                foreach (var e in entities) if (rnd.Next(2) == 0) Reads.Add((u, e));
            }
        }

        // The host is asked about the subject only; seeing an agent here would be a bug.
        private static string User(Principal p) => p.Actor is null ? p.Id : throw new InvalidOperationException("Host saw the agent.");
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(Actions.Contains((User(p), a.ActionName)));
        public Task<bool> CanUseActionAsync(Principal p, string a, CancellationToken ct) => Task.FromResult(Actions.Contains((User(p), a)));
        public Task<bool> CanReadAsync(Principal p, string e, CancellationToken ct) => Task.FromResult(Reads.Contains((User(p), e)));
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) => Task.FromResult(true);
    }
}
