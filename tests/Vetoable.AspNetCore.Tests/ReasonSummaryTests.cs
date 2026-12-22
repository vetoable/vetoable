using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>An action that takes the asker's reason after another text argument.</summary>
public sealed class NotedPrices(CatalogDb db)
{
    [AgentAction("price.change_noted", Label = "Change price")]
    public async Task ChangePrice(int id, string channel, decimal price, string? reason = null)
    {
        (await db.Items.FindAsync(id))!.Price = price;
        await db.SaveChangesAsync();
    }
}

/// <summary>ADR 0019 §8: the reason an app or an agent passes reaches the card's summary.</summary>
public class ReasonSummaryTests
{
    private static (ServiceProvider Sp, SqliteConnection Db) App()
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var s = new ServiceCollection();
        s.AddDbContext<CatalogDb>(o => o.UseSqlite(db));
        s.AddScoped<NotedPrices>();
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddVetoable<CatalogDb>(v => { v.AddActions<NotedPrices>(); v.AddAgentProfile("agent:catalog", ["price.change_noted", UpdateFieldsAction.Name]); v.UseJson("""{ "entities": { "CatalogItem": { "fields": { "RestockThreshold": { "directEdit": true } } } } }"""); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CatalogDb>();
        ctx.Database.EnsureCreated();
        ctx.Items.Add(new CatalogItem { Id = 99, Name = "Adventurer GPS Watch", Price = 109.99m });
        ctx.SaveChanges();
        return (sp, db);
    }

    private static async Task<PersonChangeSet> Card(ServiceProvider sp, string action, object args)
    {
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(action, args),
            Principal.Human("sam").Via(Principal.Agent("agent:catalog")), InitiatorKind.Agent);
        return await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: true, default);
    }

    [Fact]
    public async Task The_argument_named_reason_is_the_summary_before_any_other_text()
    {
        var (sp, db) = App();
        await using var _ = sp; await using var __ = db;
        var card = await Card(sp, "price.change_noted", new { id = 99, channel = "web", price = 99m, reason = "Competitor dropped to 99" });
        Assert.Equal("Competitor dropped to 99", card.Summary);
        var without = await Card(sp, "price.change_noted", new { id = 99, channel = "web", price = 98m });
        Assert.Equal("web", without.Summary); // no reason: the first free-text argument, as before
    }

    [Fact]
    public async Task A_direct_edit_carries_the_agents_reason()
    {
        var (sp, db) = App();
        await using var _ = sp; await using var __ = db;
        var card = await Card(sp, UpdateFieldsAction.Name, new { entity = "CatalogItem", key = "99", fields = new { RestockThreshold = 15 }, reason = "Sells out every weekend" });
        Assert.Equal("Sells out every weekend", card.Summary);
    }
}
