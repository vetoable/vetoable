using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

public class SemanticModelTests
{
    private static SemanticModel Model(Shop shop) => shop.Services.GetRequiredService<SemanticModel>();

    [Fact]
    public async Task Entities_fields_keys_and_relationships_come_from_ef_metadata()
    {
        await using var shop = new Shop();
        var m = Model(shop);

        Assert.Equal(["Attachment", "Contact", "Courier", "Label", "Ledger", "Order", "Parcel", "Refund", "Shipment", "ShipmentLine", "TaxRate", "UserRole"], m.Entities.Select(e => e.Name));
        var order = m.Entity("Order")!;
        Assert.Equal("A customer's order; refunds reduce what was paid", order.Description);

        var id = order.Fields.Single(f => f.Name == "Id");
        Assert.True(id.IsKey);
        Assert.True(id.ReadOnly); // keys are never edited by agents
        Assert.Equal(SemanticType.Decimal, order.Fields.Single(f => f.Name == "Paid").Type);

        var refunds = order.Relationships.Single(r => r.Name == "Refunds");
        Assert.Equal(("Refund", RelationshipKind.Many), (refunds.Target, refunds.Kind));
        Assert.Equal(["OrderId"], refunds.ForeignKey);
        Assert.Equal(RelationshipKind.One, m.Entity("Refund")!.Relationships.Single(r => r.Name == "Order").Kind);
        Assert.Equal(200, m.Entity("Refund")!.Fields.Single(f => f.Name == "Reason").MaxLength);
    }

    [Fact]
    public async Task Attributes_hide_mark_sensitive_and_read_only()
    {
        await using var shop = new Shop();
        var order = Model(shop).Entity("Order")!;

        Assert.DoesNotContain(order.Fields, f => f.Name == "InternalNote"); // [AgentHidden]
        var customer = order.Fields.Single(f => f.Name == "Customer");
        Assert.True(customer.Sensitive);
        Assert.Equal("Customer full name", customer.Description);

        var tax = Model(shop).Entity("TaxRate")!;
        Assert.True(tax.ReadOnly);
        Assert.All(tax.Fields, f => Assert.True(f.ReadOnly));
    }

    [Fact]
    public async Task Vetoable_tables_are_not_part_of_the_model()
    {
        await using var shop = new Shop();
        Assert.DoesNotContain(Model(shop).Entities, e => e.Name is "ChangeSetRow" or "AuditRow" or "OutboxRow");
    }

    [Fact]
    public async Task Actions_expose_parameters_category_and_approvals_without_cancellation_token()
    {
        await using var shop = new Shop();
        var a = Model(shop).Action("refunds.issue")!;

        Assert.Equal(ActionCategory.Money, a.Category);
        Assert.Equal(2, a.RequiredApprovals);
        Assert.Equal(["orderId", "amount", "reason"], a.Parameters.Select(p => p.Name));
        Assert.Equal("Amount to refund", a.Parameters.Single(p => p.Name == "amount").Description);
        Assert.Equal(shop.Actions.CurrentSignatureHash("refunds.issue"), a.SignatureHash);
    }

    [Fact]
    public async Task Hash_is_stable_and_changes_when_the_model_changes()
    {
        await using var a = new Shop();
        await using var b = new Shop();
        Assert.Equal(Model(a).Hash, Model(b).Hash);

        var changed = SemanticModelText.Create(
            Model(a).Entities.Select(e => e.Name == "Order" ? e with { Description = "changed" } : e),
            Model(a).Actions);
        Assert.NotEqual(Model(a).Hash, changed.Hash);
    }

    [Fact]
    public async Task Markdown_export_shows_what_the_agent_sees_but_not_hidden_fields()
    {
        await using var shop = new Shop();
        var md = SemanticModelText.ToMarkdown(Model(shop));

        Assert.Contains("## Order", md);
        Assert.Contains("| Customer | String | required; sensitive; direct edit; Customer full name |", md);
        Assert.Contains("## TaxRate (read-only)", md);
        Assert.Contains("refunds.issue(orderId: Integer, amount: Decimal, reason: String)", md);
        Assert.DoesNotContain("InternalNote", md);
    }

    [Fact]
    public async Task Xml_doc_comments_describe_what_has_no_Describe_attribute()
    {
        await using var shop = new Shop();
        var m = Model(shop);

        Assert.Equal("Money returned to a customer for an Order.", m.Entity("Refund")!.Description);
        Assert.Equal("A customer's order; refunds reduce what was paid", m.Entity("Order")!.Description); // [Describe] wins
        Assert.Equal("Province code, e.g. ON.", m.Entity("TaxRate")!.Fields.Single(f => f.Name == "Region").Description);
        var p = m.Action("refunds.issue")!.Parameters;
        Assert.Equal("Why the customer gets money back; shown to approvers.", p.Single(x => x.Name == "reason").Description);
        Assert.Equal("Amount to refund", p.Single(x => x.Name == "amount").Description); // [Describe] wins
    }

    [Fact]
    public async Task ChangeSet_records_the_model_it_was_proposed_against()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" }), Principal.Agent("agent:refunds"), InitiatorKind.Agent);

        Assert.Equal(Model(shop).Hash, cs.ModelHash);
        var stored = await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default);
        Assert.Equal(cs.ModelHash, stored!.ModelHash);
        var audit = await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default);
        Assert.Contains(Model(shop).Hash, audit.Single(a => a.ChangeSetId == cs.Id).PayloadJson);
    }
}
