namespace Vetoable.Core.Tests;

/// <summary>The answer "which rows does this person not see" is kept per person for a moment: two people must never share one.</summary>
public class HiddenRowsKeyTests
{
    private sealed class OnlyFor(string id) : IRowScopeCheck
    {
        public int Asked;
        public Task<bool> CanSeeChangedRowsAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanSeeChangeAsync(Principal person, EntityChange change, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(person.Id == id && person.Actor is null);
        }
    }

    [Fact]
    public async Task Two_people_whose_ids_kinds_and_agents_spell_the_same_joined_text_get_their_own_answers()
    {
        var h = new Harness(autoApply: false);
        var rows = new OnlyFor("x|Human|y");
        var service = new ChangeSetService(h.Store, h.Domain, h.Domain, new DefaultApprovalPolicy(), h.Auth, h.Domain, h.Clock, null, h.Profiles, rowScopes: rows);
        var cs = await service.ProposeAsync(h.Domain.Refund(1, 1m, ActionCategory.Ordinary), Harness.Agent, InitiatorKind.Agent);
        // Joined with "|", both were "x|Human|y|Human|": the second read the first one's answer.
        var sees = Principal.Human("x|Human|y");
        var seesNot = Principal.Human("x").Via(Principal.Agent("y|Human|"));
        Assert.True(await service.SeesEveryRowAsync(sees, cs));
        Assert.False(await service.SeesEveryRowAsync(seesNot, cs));
        Assert.Equal(2, rows.Asked); // each was asked
        Assert.True(await service.SeesEveryRowAsync(sees, cs)); // and the answer is still kept per person
        Assert.Equal(2, rows.Asked);
    }
}
