using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

// ---- an app that says nothing in its classes: everything about money and labels is in vetoable.json ----
public sealed class PlainInvoice { public int Id { get; set; } public decimal Amount { get; set; } public decimal Fee { get; set; } public string Note { get; set; } = ""; }

public sealed class PlainDb(DbContextOptions<PlainDb> o) : DbContext(o)
{
    public DbSet<PlainInvoice> Invoices => Set<PlainInvoice>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<PlainInvoice>().Property(i => i.Id).ValueGeneratedNever();
}

public sealed class PlainService(PlainDb db)
{
    public async Task Pay(int invoiceId, decimal amount, string note, CancellationToken ct)
    {
        var i = await db.Invoices.SingleAsync(x => x.Id == invoiceId, ct);
        i.Amount -= amount;
        i.Note = note;
        await db.SaveChangesAsync(ct);
    }
}

// ---- the same app saying it with attributes ----
public sealed class AttrInvoice { public int Id { get; set; } [Money(Currency = "EUR")] public decimal Amount { get; set; } public decimal Fee { get; set; } public string Note { get; set; } = ""; }

public sealed class AttrDb(DbContextOptions<AttrDb> o) : DbContext(o)
{
    public DbSet<AttrInvoice> Invoices => Set<AttrInvoice>();
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<AttrInvoice>().Property(i => i.Id).ValueGeneratedNever();
}

public sealed class AttrService(AttrDb db)
{
    [AgentAction("invoices.pay", Label = "Pay")]
    public async Task Pay(int invoiceId, [Money(Currency = "EUR")] decimal amount, string note, CancellationToken ct)
    {
        var i = await db.Invoices.SingleAsync(x => x.Id == invoiceId, ct);
        i.Amount -= amount;
        i.Note = note;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Review (e2-card): the card's settings are said in vetoable.json as well as by attributes, the same either way.</summary>
public class CardSettingsTests
{
    private const string Json = """
        {
          "entities": { "PlainInvoice": { "fields": { "Amount": { "type": "money", "currency": "EUR" } } } },
          "actions": {
            "invoices.pay": {
              "method": "Vetoable.AspNetCore.Tests.PlainService.Pay", "label": "Pay",
              "arguments": { "amount": { "type": "money", "currency": "EUR" } }
            }
          }
        }
        """;

    private static async Task<(ServiceProvider Sp, SqliteConnection Db)> App<TDb>(Action<VetoableBuilder> configure, Action<TDb> seed)
        where TDb : DbContext
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var s = new ServiceCollection();
        s.AddDbContext<TDb>(o => o.UseSqlite(db));
        s.AddScoped<PlainService>();
        s.AddScoped<AttrService>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<TDb>(configure);
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<TDb>();
            ctx.Database.EnsureCreated();
            seed(ctx);
            await ctx.SaveChangesAsync();
        }
        return (sp, db);
    }

    private static async Task<PersonChangeSet> Card(ServiceProvider sp)
    {
        var call = sp.GetRequiredService<ActionRegistry>().Call("invoices.pay", new { invoiceId = 1, amount = 12.5m, note = "paid by card" });
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(call, Principal.Human("jordan"), InitiatorKind.Human);
        return await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: true, default);
    }

    [Fact]
    public async Task Said_only_in_vetoable_json_the_card_reads_as_with_attributes()
    {
        var (plain, db1) = await App<PlainDb>(v => v.Json = VetoableJson.Parse(Json), db => db.Invoices.Add(new PlainInvoice { Id = 1, Amount = 100m }));
        var (attr, db2) = await App<AttrDb>(v => v.AddActions<AttrService>(), db => db.Invoices.Add(new AttrInvoice { Id = 1, Amount = 100m }));
        await using var _1 = plain; await using var _2 = attr; await using var _3 = db1; await using var _4 = db2;
        var (a, b) = (await Card(plain), await Card(attr));
        Assert.Equal("Pay", a.ActionLabel);
        Assert.Equal("Pay €12.50 · Plain invoice 1", a.Title.Replace(" ", ""));
        Assert.Equal(b.ActionLabel, a.ActionLabel);
        Assert.Equal(b.Title.Replace("Attr invoice", "Plain invoice"), a.Title);
        Assert.Equal(b.Summary, a.Summary);
        var (fa, fb) = (a.Changes.Single().Fields.Single(f => f.Field == "Amount"), b.Changes.Single().Fields.Single(f => f.Field == "Amount"));
        Assert.Equal(("money", "EUR"), (fa.Type, fa.Currency));
        Assert.Equal((fb.Type, fb.Currency), (fa.Type, fa.Currency));
    }

    [Theory]
    [InlineData("""{ "actions": { "invoices.pay": { "label": "Settle" } } }""", "Say it in one place")]
    [InlineData("""{ "entities": { "AttrInvoice": { "fields": { "Amount": { "type": "money", "currency": "USD" } } } } }""", "Say it in one place")]
    [InlineData("""{ "entities": { "AttrInvoice": { "fields": { "Fee": { "currency": "USD" } } } } }""", "not money")]
    [InlineData("""{ "entities": { "AttrInvoice": { "fields": { "Fee": { "type": "money", "currency": "usd" } } } } }""", "ISO 4217")]
    [InlineData("""{ "actions": { "invoices.pay": { "arguments": { "amont": { "type": "money" } } } } }""", "'amont' is not a parameter")]
    public async Task A_setting_said_two_ways_or_wrong_stops_startup(string json, string says)
    {
        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            var (sp, db) = await App<AttrDb>(v => { v.AddActions<AttrService>(); v.Json = VetoableJson.Parse(json); }, _ => { });
            await using var _1 = sp; await using var _2 = db;
            _ = sp.GetRequiredService<SemanticModel>();
        });
        Assert.Contains(says, ex.Message);
    }
}
