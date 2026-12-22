namespace Vetoable.Core.Tests;

/// <summary>
/// A model that declares nothing stamped hashes exactly as it did before ADR 0028 (commit 355fc5b): adding the stamped kind to the
/// hash changes nothing for an app that does not use it, so no library upgrade makes a model look different.
/// </summary>
public class ModelHashKnownAnswerTests
{
    public static SemanticModel Model() => SemanticModelText.Create(
        [
            new SemanticEntity("Order", "A customer's order", false,
                [
                    new SemanticField("Id", SemanticType.Integer, null, true, true, true, false),
                    new SemanticField("Customer", SemanticType.String, "Full name", true, false, false, true, 80),
                    new SemanticField("Status", SemanticType.Enum, null, true, false, false, false, null, ["Open", "Held"], DirectEdit: true),
                    new SemanticField("Paid", SemanticType.Decimal, null, true, false, false, false, null, null, true, "USD"),
                    new SemanticField("ShipTo.Street", SemanticType.String, null, false, false, false, true),
                ],
                [new SemanticRelationship("Refunds", "Refund", RelationshipKind.Many, ["OrderId"])]),
        ],
        [new SemanticAction("refunds.issue", "Refund", ActionCategory.Money, 2, [new SemanticParameter("orderId", SemanticType.Integer, null, true)], "sig-1")]);

    [Fact]
    public void A_model_without_stamped_fields_hashes_as_it_did_before_ADR_0028() =>
        Assert.Equal("8a576a006d3b2bda229d908dce1ad1d71cfb1f72607902ced7cbdb5255010488", Model().Hash);

    [Fact]
    public void A_stamped_field_changes_the_hash_and_only_then()
    {
        var plain = Model();
        var stamped = SemanticModelText.Create(
            plain.Entities.Select(e => e with { Fields = e.Fields.Select(f => f.Name == "Status" ? f with { Stamped = StampKind.Time } : f).ToList() }), plain.Actions);
        Assert.NotEqual(plain.Hash, stamped.Hash);
    }
}
