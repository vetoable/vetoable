using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Actions that save more than once and come back to a row they already wrote in the same run.</summary>
public sealed class LabelRework(ShopDb db)
{
    [AgentAction("labels.replace", Description = "Delete a label and insert it again under the same id")]
    public async Task Replace(int id, string name, CancellationToken ct)
    {
        db.Labels.Remove(await db.Labels.SingleAsync(l => l.Id == id, ct));
        await db.SaveChangesAsync(ct);
        db.Labels.Add(new Label { Id = id, Name = name });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("labels.second_draft", Description = "Create a label, delete it, and create it again")]
    public async Task SecondDraft(int id, string first, string second, CancellationToken ct)
    {
        var draft = new Label { Id = id, Name = first };
        db.Labels.Add(draft);
        await db.SaveChangesAsync(ct);
        db.Labels.Remove(draft);
        await db.SaveChangesAsync(ct);
        db.Labels.Add(new Label { Id = id, Name = second });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// One row, several saves in one run: people are shown what the run did to the row in the end, once - not each step on the way.
/// </summary>
public class SameRowTwiceTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");

    private static Shop Start()
    {
        var shop = new Shop(extra: s => s.AddScoped<LabelRework>(), configureVetoable: v => v.AddActions<LabelRework>());
        shop.Query(db => { db.Labels.Add(new Label { Id = 5, Name = "fragile" }); return db.SaveChanges(); });
        return shop;
    }

    [Fact]
    public async Task A_row_deleted_and_inserted_again_under_its_key_is_shown_as_that_row_changed()
    {
        await using var shop = Start();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("labels.replace", new { id = 5, name = "handle with care" }), Jordan, InitiatorKind.Human);
        var change = Assert.Single(cs.Diff.Changes);
        Assert.Equal(("Label", "5", ChangeKind.Modified), (change.Entity, change.Key, change.Kind));
        var name = Assert.Single(change.Fields, f => f.Field == "Name");
        Assert.Equal(("fragile", "handle with care"), (name.Before, name.After));
        Assert.Equal("fragile", shop.Query(db => db.Labels.Single().Name)); // a dry run: nothing written yet
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal("handle with care", shop.Query(db => db.Labels.Single().Name));
    }

    [Fact]
    public async Task A_row_created_deleted_and_created_again_is_shown_once_as_new_with_its_last_values()
    {
        await using var shop = Start();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("labels.second_draft", new { id = 6, first = "draft", second = "gift" }), Jordan, InitiatorKind.Human);
        var change = Assert.Single(cs.Diff.Changes);
        Assert.Equal(("Label", "6", ChangeKind.Added), (change.Entity, change.Key, change.Kind));
        var name = Assert.Single(change.Fields, f => f.Field == "Name");
        Assert.Equal((null, "gift"), (name.Before, name.After));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal(["fragile", "gift"], shop.Query(db => db.Labels.OrderBy(l => l.Id).Select(l => l.Name).ToList()));
    }
}
