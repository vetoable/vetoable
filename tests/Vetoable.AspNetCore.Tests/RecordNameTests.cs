using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Everything allowed but sensitive values: a person who may not read the name field.</summary>
public sealed class NoSensitiveReads : IVetoableAuthorizer
{
    private readonly AllowAll _all = new();
    public Task<bool> CanProposeAsync(Principal principal, ActionCall action, CancellationToken ct) => _all.CanProposeAsync(principal, action, ct);
    public Task<bool> CanApproveAsync(Principal approver, ChangeSet changeSet, CancellationToken ct) => _all.CanApproveAsync(approver, changeSet, ct);
    public Task<bool> CanReadAsync(Principal principal, string entity, CancellationToken ct) => _all.CanReadAsync(principal, entity, ct);
    public Task<bool> CanUseActionAsync(Principal principal, string actionName, CancellationToken ct) => _all.CanUseActionAsync(principal, actionName, ct);
    public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) => Task.FromResult(false);
}

/// <summary>ADR 0019 §7: records are named for people ("Restock · Adventurer GPS Watch"), not numbered ("Catalog item 99").</summary>
public class RecordNameTests
{
    private const string Restock = """{ "actions": { "stock.add": { "label": "Restock" } } """;

    private static (ServiceProvider Sp, SqliteConnection Db) App(string json, IVetoableAuthorizer? auth = null)
    {
        var db = new SqliteConnection("DataSource=:memory:");
        db.Open();
        var s = new ServiceCollection();
        s.AddDbContext<CatalogDb>(o => o.UseSqlite(db));
        s.AddScoped<CatalogActions>();
        s.AddSingleton(auth ?? new AllowAll());
        s.AddVetoable<CatalogDb>(v => { v.AddActions<CatalogActions>(); v.UseJson(json); });
        var sp = s.BuildServiceProvider();
        using var scope = sp.CreateScope();
        var ctx = scope.ServiceProvider.GetRequiredService<CatalogDb>();
        ctx.Database.EnsureCreated();
        ctx.Items.Add(new CatalogItem { Id = 99, Name = "Adventurer GPS Watch", Price = 109.99m, AvailableStock = 100 });
        ctx.Items.Add(new CatalogItem { Id = 100, Name = "Adventurer GPS Watch", Price = 89.99m, AvailableStock = 3 }); // the same name: last year's model
        ctx.SaveChanges();
        return (sp, db);
    }

    private static async Task<(ChangeSet Cs, PersonChangeSet Card)> Propose(ServiceProvider sp, string action, object args)
    {
        var cs = await sp.GetRequiredService<ChangeSetService>().ProposeAsync(sp.GetRequiredService<ActionRegistry>().Call(action, args), Principal.Human("sam"), InitiatorKind.Human);
        return (cs, await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: true, default));
    }

    [Fact]
    public async Task The_title_and_the_record_carry_its_name()
    {
        var (sp, db) = App(Restock + "}");
        await using var _ = sp; await using var __ = db;
        var (_, card) = await Propose(sp, "stock.add", new { id = 99, quantity = 7 });
        Assert.Equal("Restock · Adventurer GPS Watch · #99", card.Title);
        Assert.Equal(("Adventurer GPS Watch", "99"), (card.Changes.Single().DisplayName, card.Changes.Single().Key));
        Assert.Null(card.Changes.Single().DisplayNameNow);
    }

    [Fact]
    public async Task Two_records_with_the_same_name_are_told_apart_by_their_key()
    {
        var (sp, db) = App(Restock + "}");
        await using var _ = sp; await using var __ = db;
        var (_, a) = await Propose(sp, "stock.add", new { id = 99, quantity = 7 });
        var (_, b) = await Propose(sp, "stock.add", new { id = 100, quantity = 7 });
        Assert.Equal("Restock · Adventurer GPS Watch · #100", b.Title);
        Assert.NotEqual(a.Title, b.Title);
    }

    [Fact]
    public async Task A_rename_while_the_change_waits_is_shown_as_its_name_now()
    {
        var (sp, db) = App(Restock + "}");
        await using var _ = sp; await using var __ = db;
        var (cs, _) = await Propose(sp, "stock.add", new { id = 99, quantity = 7 });
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CatalogDb>();
            (await ctx.Items.FindAsync(99))!.Name = "Trail Watch";
            await ctx.SaveChangesAsync();
        }
        var card = await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: true, default);
        Assert.Equal(("Adventurer GPS Watch", "Trail Watch"), (card.Changes.Single().DisplayName, card.Changes.Single().DisplayNameNow));
        var list = await PeopleView.ShowAsync(sp, Principal.Human("priya"), cs, readNow: false, default);
        Assert.Null(list.Changes.Single().DisplayNameNow); // lists do not read the rows
    }

    [Fact]
    public async Task A_sensitive_name_is_masked_and_the_title_falls_back_to_label_and_key()
    {
        var (sp, db) = App(Restock + """, "entities": { "CatalogItem": { "fields": { "Name": { "sensitive": true } } } } }""", new NoSensitiveReads());
        await using var _ = sp; await using var __ = db;
        var (_, card) = await Propose(sp, "stock.add", new { id = 99, quantity = 7 });
        Assert.Equal("Restock · Catalog item 99", card.Title);
        Assert.Equal("***", card.Changes.Single().DisplayName);
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CatalogDb>();
            (await ctx.Items.FindAsync(99))!.Name = "Trail Watch";
            await ctx.SaveChangesAsync();
        }
        var again = await PeopleView.ShowAsync(sp, Principal.Human("priya"), (await sp.GetRequiredService<IChangeSetStore>().GetAsync(card.Id, default))!, readNow: true, default);
        Assert.Equal("***", again.Changes.Single().DisplayNameNow); // the name now is masked the same way
    }

    [Fact]
    public async Task A_renamed_record_is_named_as_it_was_and_a_rename_meanwhile_does_not_make_the_change_stale()
    {
        var (sp, db) = App("""{ "entities": { "CatalogItem": { "fields": { "Name": { "directEdit": true } } } } }""");
        await using var _ = sp; await using var __ = db;
        var (rename, card) = await Propose(sp, UpdateFieldsAction.Name, new { entity = "CatalogItem", key = "99", fields = new { Name = "Trail Watch" } });
        Assert.Equal("Adventurer GPS Watch", card.Changes.Single().DisplayName); // the name people know: before the change

        var (stock, _) = await Propose(sp, "stock.add", new { id = 99, quantity = 7 });
        var vetoable = sp.GetRequiredService<ChangeSetService>();
        Assert.Equal(ChangeSetStatus.Applied, (await vetoable.ApproveAsync(rename.Id, Principal.Human("priya"))).Status);
        Assert.Equal(ChangeSetStatus.Applied, (await vetoable.ApproveAsync(stock.Id, Principal.Human("priya"))).Status); // not fingerprinted
        Assert.Equal("Trail Watch", (await sp.GetRequiredService<IChangeSetStore>().GetAsync(stock.Id, default))!.AppliedDiff!.Changes.Single().DisplayName);
    }

    [Theory]
    [InlineData("Price", "is not a string field")]
    [InlineData("Nickname", "is not a string field")]
    public async Task A_display_field_that_is_not_a_string_field_stops_startup(string field, string says)
    {
        var (sp, db) = App($$"""{ "entities": { "CatalogItem": { "displayField": "{{field}}" } } }""");
        await using var _ = sp; await using var __ = db;
        var ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<SemanticModel>());
        Assert.Contains(says, ex.Message);
    }
}
