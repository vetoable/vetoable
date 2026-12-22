using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;
using Vetoable.Mcp;

namespace Shop
{
    public sealed class Customer { public int Id { get; set; } public string Name { get; set; } = ""; public string Email { get; set; } = ""; public string Phone { get; set; } = ""; public decimal CreditLimit { get; set; } }
    public sealed class Order { public int Id { get; set; } public int CustomerId { get; set; } public decimal Total { get; set; } public decimal Refunded { get; set; } }
    public sealed class Refund { public int Id { get; set; } public int OrderId { get; set; } public decimal Amount { get; set; } }
    public sealed class Product { public int Id { get; set; } public string Title { get; set; } = ""; public decimal Price { get; set; } public int ReorderLevel { get; set; } }
    public sealed class Supplier { public int Id { get; set; } public string Name { get; set; } = ""; }
    public sealed class Invoice { public int Id { get; set; } public int CustomerId { get; set; } public decimal Amount { get; set; } }
    public sealed class Payroll { public int Id { get; set; } public string Person { get; set; } = ""; public decimal Salary { get; set; } }

    /// <summary>The company of the example in docs/reference/vetoable-json.md: the entities its vetoable.json names.</summary>
    public sealed class CompanyContext(DbContextOptions<CompanyContext> options) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<Refund> Refunds => Set<Refund>();
        public DbSet<Product> Products => Set<Product>();
        public DbSet<Supplier> Suppliers => Set<Supplier>();
        public DbSet<Invoice> Invoices => Set<Invoice>();
        public DbSet<Payroll> Payrolls => Set<Payroll>();
    }
}

// The methods the example's "actions" name, where it names them.
namespace Shop.Billing
{
    public sealed class RefundService(CompanyContext db)
    {
        public async Task IssueRefund(int orderId, decimal amount, string? reason = null, CancellationToken ct = default)
        {
            var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
            if (order.Refunded + amount > order.Total) throw new BusinessRuleException("A refund is never more than the order's total.");
            order.Refunded += amount;
            db.Refunds.Add(new Refund { OrderId = orderId, Amount = amount });
            await db.SaveChangesAsync(ct);
        }
    }
}

namespace Shop.Risk
{
    public sealed class CreditService(CompanyContext db)
    {
        public async Task RaiseCreditLimit(int customerId, decimal newLimit, CancellationToken ct = default)
        {
            var customer = await db.Customers.SingleAsync(c => c.Id == customerId, ct);
            if (newLimit > customer.CreditLimit * 2) throw new BusinessRuleException("A credit limit is at most doubled in one step.");
            customer.CreditLimit = newLimit;
            await db.SaveChangesAsync(ct);
        }
    }
}

namespace Shop.Catalog
{
    public sealed class PriceService(CompanyContext db)
    {
        public async Task ChangePrice(int productId, decimal price, CancellationToken ct = default)
        {
            var product = await db.Products.SingleAsync(p => p.Id == productId, ct);
            product.Price = price;
            await db.SaveChangesAsync(ct);
        }
    }
}

namespace Examples.Tests
{
    using System.Text.RegularExpressions;
    using Shop;

    /// <summary>
    /// docs/reference/vetoable-json.md. The tables of the page are compared with schema/vetoable.schema.json (which another test
    /// keeps identical to the parser), so a key cannot be on the page and not in the product, or the other way round. The page's
    /// example and its direct-edit piece are taken from the page and given to an app as its vetoable.json.
    /// </summary>
    public class VetoableJsonPageTests
    {
        private const string Page = "docs/reference/vetoable-json.md";

        // ---- The tables

        private static readonly JsonElement Schema = JsonDocument.Parse(DocScript.Read("schema/vetoable.schema.json")).RootElement;

        /// <summary>The rows of the table under a heading of the page: property name → the text of its Type cell.</summary>
        private static Dictionary<string, string> Table(string heading)
        {
            var page = DocScript.Read(Page);
            var at = page.IndexOf($"\n{heading}\n", StringComparison.Ordinal);
            Assert.True(at >= 0, $"{Page}: no heading '{heading}'");
            var section = page[(at + heading.Length + 2)..];
            if (Regex.Match(section, @"^#{2,3} ", RegexOptions.Multiline) is { Success: true } next) section = section[..next.Index];
            // A cell may hold an escaped bar (`Ordinary` \| `Money`), which is not the end of the cell.
            return Regex.Matches(section, @"^\| `(?<name>[^`]+)` \| (?<type>(?:\\\||[^|])+) \|", RegexOptions.Multiline).ToDictionary(m => m.Groups["name"].Value, m => m.Groups["type"].Value);
        }

        [Theory]
        [InlineData("## Top level", null)]
        [InlineData("## entities", "entity")]
        [InlineData("### fields", "field")]
        [InlineData("## actions", "action")]
        [InlineData("### arguments", "argument")]
        [InlineData("## agents", "agent")]
        public void A_table_of_the_page_lists_exactly_the_properties_of_the_schema_and_the_values_of_its_enums(string heading, string? definition)
        {
            var node = definition is null ? Schema : Schema.GetProperty("$defs").GetProperty(definition);
            var table = Table(heading);
            Assert.Equal(node.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal), table.Keys.Order(StringComparer.Ordinal));
            foreach (var property in node.GetProperty("properties").EnumerateObject().Where(p => p.Value.TryGetProperty("enum", out _)))
            {
                var values = property.Value.GetProperty("enum").EnumerateArray().Select(v => v.GetString()!).ToList();
                var shown = Regex.Matches(table[property.Name], "`\"?(?<value>\\w+)\"?`").Select(m => m.Groups["value"].Value).ToList();
                Assert.Equal(values.Order(StringComparer.Ordinal), shown.Order(StringComparer.Ordinal));
            }
        }

        [Fact]
        public void Every_piece_of_vetoable_json_on_a_page_is_given_to_an_app_by_a_test()
        {
            (string, string)[] used =
            [
                ("docs/limits.md", "stamped-fields"),
                ("docs/recipes/app-outbox.md", "own-event-log"),
                (Page, "direct-edits"),
                (Page, "three-processes"),
            ];
            Assert.Equal(used.Order(), DocJson.All().Order());
        }

        // ---- The example: three processes in one company

        private static Task<PageApp<CompanyContext>> Company(string json) => PageApp<CompanyContext>.StartAsync(json,
            seed: db =>
            {
                db.Customers.Add(new Customer { Name = "Acme", Email = "buyer@acme.example", Phone = "555-0100", CreditLimit = 1000 });
                db.Orders.Add(new Order { CustomerId = 1, Total = 100 });
                db.Products.Add(new Product { Title = "Mug", Price = 9, ReorderLevel = 5 });
                db.Suppliers.Add(new Supplier { Name = "Clayworks" });
                db.Invoices.Add(new Invoice { CustomerId = 1, Amount = 100 });
                db.Payrolls.Add(new Payroll { Person = "Sam", Salary = 1 });
            },
            services: s => s.AddScoped<Shop.Billing.RefundService>().AddScoped<Shop.Risk.CreditService>().AddScoped<Shop.Catalog.PriceService>());

        private static Principal For(string agent) => Principal.Human("priya").Via(Principal.Agent(agent));

        private static VetoableToolset Tools(PageApp<CompanyContext> app) => new(app.Services, app.Services.GetRequiredService<SemanticModel>(), new VetoableToolOptions());

        private static async Task<ChangeSet> SuggestAs(PageApp<CompanyContext> app, string agent, string action, object arguments)
        {
            using var scope = app.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ChangeSetService>()
                .ProposeAsync(scope.ServiceProvider.GetRequiredService<ActionRegistry>().Call(action, arguments), For(agent), InitiatorKind.Agent);
        }

        [Fact]
        public async Task The_example_gives_each_agent_its_actions_and_its_entities_and_nothing_else()
        {
            await using var app = await Company(DocJson.File(Page, "three-processes"));
            var tools = Tools(app);
            string[] reads = ["describe_entity", "describe_model", "get", "query", "vetoable_changeset_status"];
            async Task<(string Tools, string Entities)> Sees(string agent) =>
                (string.Join(",", tools.CreateTools(For(agent)).Select(t => t.Name).Except(reads).Order(StringComparer.Ordinal)),
                 string.Join(",", (await tools.CreateView(For(agent)).ModelAsync(default)).Entities.Select(e => e.Name).Order(StringComparer.Ordinal)));

            // "Agents call them as tools with dots replaced by underscores"; "actions": what it may propose; "entities": what it may see.
            Assert.Equal(("refunds_issue", "Customer,Order,Refund"), await Sees("agent:support"));
            Assert.Equal(("credit_raise", "Customer,Invoice"), await Sees("agent:risk"));
            Assert.Equal(("prices_change,vetoable_update_fields", "Product,Supplier"), await Sees("agent:purchasing"));
            // "As soon as you declare one profile, an agent without a profile may do nothing."
            Assert.Equal(("", ""), await Sees("agent:someone-else"));

            // "The support agent cannot touch credit limits ...: credit.raise is not in its profile".
            var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => SuggestAs(app, "agent:support", "credit.raise", new { customerId = 1, newLimit = 1500 }));
            Assert.Equal("priya via agent:support may not propose credit.raise.", refused.Message);
            // The risk agent can, through the app's method, although the field is read-only; "requiresApproval": 2.
            var raise = await SuggestAs(app, "agent:risk", "credit.raise", new { customerId = 1, newLimit = 1500 });
            Assert.Equal((ChangeSetStatus.Pending, 2), (raise.Status, raise.RequiredApprovals));
            // Your method's rule holds: "at most double in one step".
            await Assert.ThrowsAnyAsync<Exception>(() => SuggestAs(app, "agent:risk", "credit.raise", new { customerId = 1, newLimit = 5000 }));
        }

        [Fact]
        public async Task The_example_says_what_agents_read_about_the_data_and_masks_what_is_sensitive()
        {
            await using var app = await Company(DocJson.File(Page, "three-processes"));
            var view = Tools(app).CreateView(For("agent:support"));
            var model = await view.ModelAsync(default);

            var customer = model.Entity("Customer")!;
            Assert.Equal("A company that buys from us", customer.Description);                       // entity "description"
            Assert.True(customer.Fields.Single(f => f.Name == "Email").Sensitive);                    // field "sensitive"
            Assert.True(customer.Fields.Single(f => f.Name == "Phone").Sensitive);
            var limit = customer.Fields.Single(f => f.Name == "CreditLimit");
            Assert.Equal(("How much the customer may owe us", true), (limit.Description, limit.ReadOnly)); // field "description", "readOnly"
            var total = model.Entity("Order")!.Fields.Single(f => f.Name == "Total");
            Assert.Equal((true, "USD"), (total.Money, total.Currency));                               // field "type": "money", "currency"

            // "its value is always *** in every result"
            var row = Assert.Single(await view.RowsAsync("Customer", [new Dictionary<string, object?> { ["Id"] = 1, ["Name"] = "Acme", ["Email"] = "buyer@acme.example", ["Phone"] = "555-0100" }], default));
            Assert.Equal(("Acme", "***", "***"), (row["Name"], row["Email"], row["Phone"]));

            // "Payroll": hidden: no agent sees it, whatever its profile; "Invoice": read-only for the agent that sees it.
            var risk = await Tools(app).CreateView(For("agent:risk")).ModelAsync(default);
            Assert.True(risk.Entity("Invoice")!.ReadOnly);
            foreach (var agent in new[] { "agent:support", "agent:risk", "agent:purchasing" })
                Assert.Null((await Tools(app).CreateView(For(agent)).ModelAsync(default)).Entity("Payroll"));

            // "displayField": "Title", and a field marked "directEdit".
            var product = (await Tools(app).CreateView(For("agent:purchasing")).ModelAsync(default)).Entity("Product")!;
            Assert.Equal("Title", product.DisplayField);
            Assert.Equal(["ReorderLevel"], product.Fields.Where(f => f.DirectEdit).Select(f => f.Name));
        }

        [Fact]
        public async Task The_example_decides_how_many_approve_and_what_the_card_says()
        {
            await using var app = await Company(DocJson.File(Page, "three-processes"));

            // "category": "Money" → two approvals; "label" starts the title and the money argument is in it, in its currency.
            var (_, refund) = await app.SuggestAsync("priya", "refunds.issue", new { orderId = 1, amount = 20, reason = "Arrived broken" });
            Assert.Equal(2, refund.GetProperty("requiredApprovals").GetInt32());
            Assert.Equal("Refund", refund.GetProperty("actionLabel").GetString());
            Assert.StartsWith("Refund $20.00", refund.GetProperty("title").GetString());
            // "The reason for people": a parameter named reason is the change's summary.
            Assert.Equal("Arrived broken", refund.GetProperty("summary").GetString());

            // "requiresApproval": 2 on an ordinary action; none on the third: one approval.
            var (_, raise) = await app.SuggestAsync("priya", "credit.raise", new { customerId = 1, newLimit = 1500 });
            Assert.Equal(2, raise.GetProperty("requiredApprovals").GetInt32());
            var (_, price) = await app.SuggestAsync("priya", "prices.change", new { productId = 1, price = 10 });
            Assert.Equal(1, price.GetProperty("requiredApprovals").GetInt32());
            // "displayField": the record is named by its Title on the card.
            Assert.Equal("Mug", price.GetProperty("changes")[0].GetProperty("displayName").GetString());

            // An agent's "name" is what approvers read beside the person.
            var viaAgent = await SuggestAs(app, "agent:support", "refunds.issue", new { orderId = 1, amount = 5 });
            var card = await app.As("marcus").GetFromJsonAsync<JsonElement>($"/vetoable/changesets/{viaAgent.Id}");
            Assert.Equal("Support assistant", card.GetProperty("authorAgent").GetString());

            // The read-only field and the field that is not marked cannot be direct edits; the marked one can, for people as for agents.
            Assert.Equal(201, (await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "Product", key = "1", fields = new { ReorderLevel = 7 } })).Status);
            var (status, problem) = await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "Product", key = "1", fields = new { Price = 7 } });
            Assert.Equal((403, "'Product.Price' is not open to direct edits: change it through the app's own action."), (status, problem.GetProperty("detail").GetString()));
            Assert.Equal(403, (await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "Customer", key = "1", fields = new { CreditLimit = 9000 } })).Status);
            Assert.Equal(ChangeSetStatus.Pending, (await SuggestAs(app, "agent:purchasing", "vetoable.update_fields", new { entity = "Product", key = "1", fields = new { ReorderLevel = 8 } })).Status);
        }

        /// <summary>"Strict: comments and trailing commas are allowed; an unknown property is an error", and the errors at startup the page lists.</summary>
        [Fact]
        public async Task The_file_is_read_strictly_and_startup_names_what_is_wrong()
        {
            var example = DocJson.File(Page, "three-processes");
            Assert.Contains("// support: refunds", example); // the example has comments, and the app started with it above

            async Task<string> Refused(string from, string to)
            {
                Assert.Contains(from, example);
                var error = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var app = await Company(example.Replace(from, to)); });
                return error.Message;
            }

            await using (var withTrailingComma = await Company(example.Replace("\"httpRead\": [\"rates.example.com\"]", "\"httpRead\": [\"rates.example.com\",],"))) { }

            // A misspelled key: a sentence that names the file, the key, where it stands and the key that was meant - the page quotes it.
            var typo = await Refused("\"Invoice\": { \"readOnly\": true }", "\"Invoice\": { \"readOnyl\": true }");
            Assert.Matches("""^vetoable\.json, line \d+: "readOnyl" under "entities\.Invoice" is not a key Vetoable knows\. Did you mean "readOnly"\? """, typo);
            Assert.DoesNotContain(".NET", typo);
            Assert.Contains($"`{typo}`", DocScript.Read(Page)); // word for word, the line of the page's own example included
            // The message the page quotes, word for word.
            var noField = await Refused("\"Phone\":       { \"sensitive\": true },", "\"Phone\": { \"sensitive\": true }, \"Asignee\": { \"hidden\": true },");
            Assert.Equal("vetoable.json names field 'Customer.Asignee', which the entity does not have.", noField);
            Assert.Contains($"`{noField}`", DocScript.Read(Page));
            Assert.Contains("displayField 'Price' of Product is not a string field", await Refused("\"displayField\": \"Title\"", "\"displayField\": \"Price\""));
            Assert.Contains("names 0 methods", await Refused("Shop.Catalog.PriceService.ChangePrice", "Shop.Catalog.PriceService.ChangePrise"));
            Assert.Contains("'prices.restore', which is not a registered action", await Refused("\"description\": \"Change the list price of a product\"", "\"undo\": \"prices.restore\""));
            Assert.Contains("ReorderLevel", await Refused("\"ReorderLevel\": { \"directEdit\": true }", "\"ReorderLevel\": { \"directEdit\": true, \"readOnly\": true }"));
            Assert.Contains("currency", await Refused("\"Refunded\": { \"description\"", "\"Refunded\": { \"currency\": \"USD\", \"description\""), StringComparison.OrdinalIgnoreCase);
        }

        // ---- "Direct edits"

        public sealed class CatalogItem { public int Id { get; set; } public string Name { get; set; } = ""; public int RestockThreshold { get; set; } public decimal Price { get; set; } }

        public sealed class CatalogContext(DbContextOptions<CatalogContext> options) : DbContext(options)
        {
            public DbSet<CatalogItem> Items => Set<CatalogItem>();
        }

        private static Task<PageApp<CatalogContext>> Catalog(string? json) =>
            PageApp<CatalogContext>.StartAsync(json, seed: db => db.Items.Add(new CatalogItem { Name = "Adventurer GPS Watch", RestockThreshold = 5, Price = 199 }));

        [Fact]
        public async Task The_direct_edit_piece_opens_its_two_fields_and_no_other_and_money_needs_two_approvals()
        {
            await using var app = await Catalog(DocJson.File(Page, "direct-edits"));

            // "It takes an optional reason, shown to approvers as the change's summary."
            var (status, threshold) = await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "CatalogItem", key = "1", fields = new { RestockThreshold = 9 }, reason = "The supplier is slow this month" });
            Assert.Equal((201, 1), (status, threshold.GetProperty("requiredApprovals").GetInt32()));
            Assert.Equal("The supplier is slow this month", threshold.GetProperty("summary").GetString());
            Assert.Equal(("5", "9"), PageApp<CatalogContext>.Field(threshold, "CatalogItem", "RestockThreshold"));

            // "A change that writes a money field gets the category Money (two approvals by default)."
            var (_, price) = await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "CatalogItem", key = "1", fields = new { Price = 210 } });
            Assert.Equal(2, price.GetProperty("requiredApprovals").GetInt32());

            // "it edits only fields marked directEdit"
            Assert.Equal(403, (await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "CatalogItem", key = "1", fields = new { Name = "Watch" } })).Status);

            var (_, applied) = await app.ApproveAsync("marcus", threshold);
            Assert.Equal("Applied", applied.GetProperty("status").GetString());
            Assert.Equal(9, app.Read(db => db.Items.Single().RestockThreshold));
        }

        /// <summary>"Off by default: without any such field the action does not exist."</summary>
        [Fact]
        public async Task Without_a_marked_field_there_is_no_direct_edit()
        {
            await using var app = await Catalog(null);
            var (status, _) = await app.SuggestAsync("priya", "vetoable.update_fields", new { entity = "CatalogItem", key = "1", fields = new { RestockThreshold = 9 } });
            Assert.True(status is 403 or 404 or 422, $"{status}");
            Assert.Equal(5, app.Read(db => db.Items.Single().RestockThreshold));
        }
    }
}
