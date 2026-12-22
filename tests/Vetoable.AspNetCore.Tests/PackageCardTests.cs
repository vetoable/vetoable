using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0026 points 5 and 6 on the card: a package's own rows are read by its named right, trial and real are never twins, the instructions used are on the card.</summary>
public class PackageCardTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");

    private static Shop Make() => new(extra: s => s.AddVetoablePackage(new FakePackage(1)), configureVetoable: v => v.AddPackageActions<FakeActions>("fake"));

    private static async Task<PersonChangeSet> Card(Shop shop, Principal me, ChangeSet cs)
    {
        using var scope = shop.Services.CreateScope();
        return await PeopleView.ShowAsync(scope.ServiceProvider, me, cs, readNow: true, default);
    }

    [Fact]
    public async Task The_card_of_a_package_action_shows_its_rows_to_whoever_holds_the_named_right_even_when_the_host_has_no_read_policy_for_them()
    {
        await using var shop = Make();
        shop.Auth.Rights.Add("lessons.manage");
        shop.Auth.Hidden.Add("priya:FakeNote"); // a host that denies what it has never heard of
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("fake.notes.add", new { id = 1, text = "first" }), Jordan, InitiatorKind.Human);
        var shown = await Card(shop, Priya, cs);
        Assert.False(shown.HasChangesYouCannotSee);
        Assert.Contains(shown.Changes, c => c.Entity == "FakeNote" && c.Fields.Any(f => f.Field == "Text" && f.After == "first"));
        Assert.True(shown.CanApprove);
        shop.Auth.Rights.Clear(); // no right: the rows are hidden and it cannot be approved
        var hidden = await Card(shop, Priya, cs);
        Assert.True(hidden.HasChangesYouCannotSee);
        Assert.False(hidden.CanApprove);
    }

    [Fact]
    public async Task A_trial_and_a_real_suggestion_with_the_same_diff_are_not_twins_on_the_card_and_two_of_a_kind_are()
    {
        await using var shop = new Shop();
        ActionCall Hold() => shop.Actions.Call("orders.hold", new { orderId = 1048, note = "same" });
        var agent = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));
        var real1 = await shop.Vetoable.ProposeAsync(Hold(), agent, InitiatorKind.Agent);
        var trial1 = await shop.Vetoable.ProposeAsync(Hold(), agent, InitiatorKind.Agent, options: new ProposeOptions { IsTrial = true });
        Assert.Empty((await Card(shop, Priya, real1)).SamePending); // the trial one is not its twin
        Assert.Empty((await Card(shop, Priya, trial1)).SamePending);
        var real2 = await shop.Vetoable.ProposeAsync(Hold(), agent, InitiatorKind.Agent);
        var trial2 = await shop.Vetoable.ProposeAsync(Hold(), agent, InitiatorKind.Agent, options: new ProposeOptions { IsTrial = true });
        Assert.Equal([real1.Id], (await Card(shop, Priya, real2)).SamePending.Select(t => t.Id));
        Assert.Equal([trial1.Id], (await Card(shop, Priya, trial2)).SamePending.Select(t => t.Id));
    }

    [Fact]
    public async Task The_card_carries_the_instructions_its_run_used_by_source_id_and_version_and_never_their_text()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Principal.Human("sam").Via(Principal.Agent("agent:mcp")), InitiatorKind.Agent,
            options: new ProposeOptions { Instructions = [new InstructionRef("lessons", "l1", 2), new InstructionRef("lessons", "l2", 1)] });
        var shown = await Card(shop, Priya, cs);
        Assert.Equal([("lessons", "l1", 2), ("lessons", "l2", 1)], shown.Instructions.Select(i => (i.Source, i.Id, i.Version)));
        var json = JsonSerializer.Serialize(shown, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"instructions\":[{\"source\":\"lessons\",\"id\":\"l1\",\"version\":2}", json);
        var plain = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "y" }), Jordan, InitiatorKind.Human);
        Assert.Empty((await Card(shop, Priya, plain)).Instructions);
    }
}
