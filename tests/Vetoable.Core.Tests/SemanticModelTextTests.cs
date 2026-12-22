namespace Vetoable.Core.Tests;

/// <summary>
/// The model's hash names what agents and approvers were told the data means (ChangeSet.ModelHash): any fact they see changes it,
/// the order things were declared in does not. The Markdown export is what developers read to check what agents will see.
/// </summary>
public class SemanticModelTextTests
{
    private static SemanticField Id => new("Id", SemanticType.Integer, null, true, true, true, false);
    private static SemanticField Status => new("Status", SemanticType.Enum, "Where the order is", true, false, false, false, 32, ["Open", "Held"]);
    private static SemanticEntity Order => new("Order", "A customer's order", false, [Id, Status], [new("Lines", "Line", RelationshipKind.Many, ["OrderId"])]);
    private static SemanticEntity Line => new("Line", null, true, [Id, new("Total", SemanticType.Decimal, null, false, false, false, true, DirectEdit: true)], []);
    private static SemanticAction Hold => new("orders.hold", "Hold an order", ActionCategory.Ordinary, 2,
        [new("orderId", SemanticType.Integer, null, true), new("note", SemanticType.String, null, false)], "sig1");

    private static string Hash(SemanticEntity order, SemanticAction hold) => SemanticModelText.Create([order, Line], [hold]).Hash;

    [Fact]
    public void The_hash_ignores_declaration_order()
    {
        Assert.Equal(SemanticModelText.Create([Order, Line], [Hold]).Hash, SemanticModelText.Create([Line, Order with { Fields = [Status, Id] }], [Hold]).Hash);
        Assert.Equal(["Line", "Order"], SemanticModelText.Create([Order, Line], []).Entities.Select(e => e.Name));
        var b = Hold with { Name = "a.first" };
        Assert.Equal(["a.first", "orders.hold"], SemanticModelText.Create([], [Hold, b]).Actions.Select(a => a.Name));
        Assert.Equal(64, SemanticModelText.Create([], []).Hash.Length);
    }

    public static TheoryData<string, SemanticEntity, SemanticAction> Changes => new()
    {
        { "entity name", Order with { Name = "Orders" }, Hold },
        { "entity read-only", Order with { ReadOnly = true }, Hold },
        { "entity description", Order with { Description = "x" }, Hold },
        { "field name", Order with { Fields = [Id, Status with { Name = "State" }] }, Hold },
        { "field type", Order with { Fields = [Id, Status with { Type = SemanticType.String }] }, Hold },
        { "field required", Order with { Fields = [Id, Status with { Required = false }] }, Hold },
        { "field key", Order with { Fields = [Id, Status with { IsKey = true }] }, Hold },
        { "field read-only", Order with { Fields = [Id, Status with { ReadOnly = true }] }, Hold },
        { "field sensitive", Order with { Fields = [Id, Status with { Sensitive = true }] }, Hold },
        { "field length", Order with { Fields = [Id, Status with { MaxLength = 33 }] }, Hold },
        { "field values", Order with { Fields = [Id, Status with { EnumValues = ["Open"] }] }, Hold },
        { "field description", Order with { Fields = [Id, Status with { Description = "y" }] }, Hold },
        { "field direct edit", Order with { Fields = [Id, Status with { DirectEdit = true }] }, Hold },
        { "relationship name", Order with { Relationships = [new("Items", "Line", RelationshipKind.Many, ["OrderId"])] }, Hold },
        { "relationship target", Order with { Relationships = [new("Lines", "Item", RelationshipKind.Many, ["OrderId"])] }, Hold },
        { "relationship kind", Order with { Relationships = [new("Lines", "Line", RelationshipKind.One, ["OrderId"])] }, Hold },
        { "relationship key", Order with { Relationships = [new("Lines", "Line", RelationshipKind.Many, ["OrderNo"])] }, Hold },
        { "action name", Order, Hold with { Name = "orders.freeze" } },
        { "action code", Order, Hold with { SignatureHash = "sig2" } },
        { "action category", Order, Hold with { Category = ActionCategory.Money } },
        { "action approvals", Order, Hold with { RequiredApprovals = 3 } },
        { "action description", Order, Hold with { Description = "Freeze" } },
    };

    [Theory, MemberData(nameof(Changes))]
    public void Every_fact_an_agent_sees_changes_the_hash(string what, SemanticEntity order, SemanticAction hold)
    {
        Assert.False(Hash(Order, Hold) == Hash(order, hold), what);
    }

    [Fact]
    public void The_markdown_lists_entities_fields_relationships_and_actions()
    {
        var model = SemanticModelText.Create([Order, Line], [Hold, Hold with { Name = "orders.free", RequiredApprovals = null, Parameters = [] }]);
        var expected = $"""
            # Semantic model

            Hash: `{model.Hash[..12]}`

            ## Line (read-only)

            | Field | Type | Notes |
            |---|---|---|
            | Id | Integer | key; required; read-only |
            | Total | Decimal | sensitive; direct edit |


            ## Order
            A customer's order

            | Field | Type | Notes |
            |---|---|---|
            | Id | Integer | key; required; read-only |
            | Status | Enum | required; max 32; Open / Held; Where the order is |

            - → Lines: many Line

            ## Actions

            - `orders.free()` — Hold an order [Ordinary]
            - `orders.hold(orderId: Integer, note: String?)` — Hold an order [Ordinary, 2 approvals]

            """;
        Assert.Equal(expected.ReplaceLineEndings(), SemanticModelText.ToMarkdown(model).ReplaceLineEndings());
    }
}
