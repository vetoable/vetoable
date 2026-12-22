namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0019 §4, F6, F11, N6: the field edit changes only fields the app opens to direct edits, of a record the asker may see.
/// What is not there, not readable, read-only, sensitive for an agent or not open is refused with its reason, and nothing waits.
/// </summary>
public class FieldEditRefusalsTests
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Agent = Jordan.Via(Principal.Agent("agent:mcp"));

    private static Task<ChangeSet> Edit(Shop shop, Principal who, string entity, string key, object fields) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call(BuiltInActionNames.UpdateFields, new { entity, key, fields }), who,
            who.ActingAgent is null ? InitiatorKind.Human : InitiatorKind.Agent);

    private static async Task<string> Refused<T>(Shop shop, Principal who, string entity, string key, object fields) where T : Exception =>
        (await Assert.ThrowsAnyAsync<T>(() => Edit(shop, who, entity, key, fields))).Message;

    [Fact]
    public async Task What_is_not_there_or_not_readable_is_one_answer()
    {
        await using var shop = new Shop();
        Assert.Equal("Unknown entity 'Nope'.", await Refused<VetoableException>(shop, Jordan, "Nope", "1", new { Status = "x" }));
        shop.Auth.Hidden.Add("jordan:Order");
        Assert.Equal("Unknown entity 'Order'.", await Refused<VetoableException>(shop, Jordan, "Order", "1048", new { Status = "x" }));
        shop.Auth.Hidden.Clear();
        Assert.Equal("Order 4242 was not found.", await Refused<VetoableException>(shop, Jordan, "Order", "4242", new { Status = "x" }));
        Assert.Equal("Order abc was not found.", await Refused<VetoableException>(shop, Jordan, "Order", "abc", new { Status = "x" }));
        Assert.Equal("No fields to change.", await Refused<VetoableException>(shop, Jordan, "Order", "1048", new { }));
    }

    [Fact]
    public async Task Only_fields_open_to_direct_edits_change_and_each_refusal_says_why()
    {
        await using var shop = new Shop();
        Assert.Equal("'TaxRate' is read-only for agents.", await Refused<VetoableForbiddenException>(shop, Jordan, "TaxRate", "1", new { Region = "QC" }));
        Assert.Equal("'Order' has no editable field 'InternalNote'.", await Refused<VetoableForbiddenException>(shop, Jordan, "Order", "1048", new { InternalNote = "x" }));
        Assert.Equal("'Order.Id' is read-only.", await Refused<VetoableForbiddenException>(shop, Jordan, "Order", "1048", new { Id = 1 }));
        Assert.Equal("'Order.Paid' is not open to direct edits: change it through the app's own action.",
            await Refused<VetoableForbiddenException>(shop, Jordan, "Order", "1048", new { Paid = 1 }));
        Assert.Equal("'Order.Customer' is sensitive: agents cannot change it.",
            await Refused<VetoableForbiddenException>(shop, Agent, "Order", "1048", new { Customer = "Eve" }));

        var person = await Edit(shop, Jordan, "Order", "1048", new { customer = "Eve", Region = "QC" }); // a person may; a field name in any case
        Assert.Equal([("Customer", "Sam", "Eve"), ("Region", "ON", "QC")], person.Diff.Changes.Single().Fields.Select(f => (f.Field, f.Before, f.After)).Order());
        var agent = await Edit(shop, Agent, "Order", "1049", new { Status = "Held" });
        Assert.Equal(("Order", "1049", "Held"), (agent.Diff.Changes.Single().Entity, agent.Diff.Changes.Single().Key, agent.Diff.Changes.Single().Fields.Single().After));
        Assert.Equal(["Delivered", "Delivered"], shop.Query(db => db.Orders.OrderBy(o => o.Id).Select(o => o.Status).ToList()));
    }
}
