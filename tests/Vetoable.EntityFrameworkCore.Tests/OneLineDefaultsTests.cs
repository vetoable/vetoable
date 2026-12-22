using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>An app table named like one of Vetoable's: on SQLite (no schemas) they would be the same table.</summary>
public sealed class Clash
{
    public int Id { get; set; }
}

public sealed class ClashDb(DbContextOptions<ClashDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.Entity<Clash>().ToTable("ChangeSets");
}

/// <summary>
/// ADR 0011 §3, retro S4-1, S4-9, S4-15, ADR 0006: what the one line brings by itself and what it refuses at startup. The
/// default agent profile (every action but undo) comes only with the default authorizer; the startup notes say which
/// vetoable.json was used; a required row scope, and Vetoable's table names on SQLite, are checked before anything runs.
/// </summary>
public class OneLineDefaultsTests
{
    private static ServiceProvider App<TDb>(SqliteConnection db, Action<VetoableBuilder>? configure = null, bool ownAuthorizer = false) where TDb : DbContext
    {
        var s = new ServiceCollection();
        if (ownAuthorizer) s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddDbContext<TDb>(o => o.UseSqlite(db));
        s.AddScoped<OrderService>();
        s.AddVetoable<TDb>(v => { v.AddActions<OrderService>(); configure?.Invoke(v); });
        return s.BuildServiceProvider();
    }

    private static async Task<SqliteConnection> Db()
    {
        var c = new SqliteConnection("DataSource=:memory:");
        await c.OpenAsync();
        return c;
    }

    [Fact]
    public async Task Without_declared_profiles_every_agent_may_use_every_action_but_undo_with_the_default_authorizer_only()
    {
        await using var db = await Db();
        await using var app = App<ShopDb>(db);
        Assert.NotNull(app.GetRequiredService<IVetoableAuthorizer>() as DefaultVetoableAuthorizer);
        var profile = app.GetRequiredService<AgentProfiles>().Find("agent:any")!;
        Assert.True(profile.AllowsAction("refunds.issue"));
        Assert.False(profile.AllowsAction(RevertAction.Name));

        var services = new ServiceCollection();
        services.AddDbContext<ShopDb>(o => o.UseSqlite(db));
        services.AddVetoable<ShopDb>(v => v.AddActions<OrderService>());
        var defaults = services.BuildServiceProvider().GetRequiredService<VetoableDefaults>();
        Assert.NotNull(defaults.ProfileIfDefaultAuthorizer(services));
        services.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        Assert.Null(defaults.ProfileIfDefaultAuthorizer(services));
    }

    [Fact]
    public async Task A_hosts_own_authorizer_or_declared_profiles_bring_no_default_profile()
    {
        await using var db = await Db();
        await using (var own = App<ShopDb>(db, ownAuthorizer: true))
        {
            _ = own.GetRequiredService<IVetoableAuthorizer>();
            Assert.Null(own.GetRequiredService<AgentProfiles>().Find("agent:any"));
        }
        await using var declared = App<ShopDb>(db, v => v.AddAgentProfile("agent:refunds", ["refunds.issue"]));
        _ = declared.GetRequiredService<IVetoableAuthorizer>();
        Assert.Null(declared.GetRequiredService<AgentProfiles>().Find("agent:any"));
        Assert.NotNull(declared.GetRequiredService<AgentProfiles>().Find("agent:refunds"));
        Assert.Null(declared.GetRequiredService<VetoableDefaults>().ProfileIfDefaultAuthorizer(new ServiceCollection()));
    }

    [Fact]
    public async Task The_startup_notes_say_where_the_rules_came_from()
    {
        await using var db = await Db();
        await using (var none = App<ShopDb>(db))
            Assert.Contains("No vetoable.json: only attributes and code configure Vetoable.", none.GetRequiredService<VetoableHealth>().Notes);
        await using var given = App<ShopDb>(db, v => v.UseJson("""{ "httpRead": ["api.example.test"] }"""));
        Assert.Contains("vetoable.json given in code.", given.GetRequiredService<VetoableHealth>().Notes);
        Assert.Contains("api.example.test", given.GetRequiredService<DatabaseDeclarations>().HttpReadHosts);
    }

    [Fact]
    public async Task A_required_row_scope_must_cover_every_entity()
    {
        await using var db = await Db();
        await using var app = App<ShopDb>(db, v => v.RequireRowScope().AllRows<Order>());
        var ex = Assert.Throws<InvalidOperationException>(() => app.GetRequiredService<SemanticModel>());
        Assert.Contains("Refund", ex.Message);
        Assert.DoesNotContain("Order,", ex.Message);

        await using var covered = App<ShopDb>(db, v => v.RequireRowScope().AllRows<Order>().AllRows<Refund>().AllRows<TaxRate>()
            .AllRows<Shipment>().AllRows<ShipmentLine>().AllRows<UserRole>().AllRows<Attachment>().AllRows<Parcel>().AllRows<Courier>().AllRows<Ledger>().AllRows<Contact>().AllRows<Label>());
        Assert.NotNull(covered.GetRequiredService<SemanticModel>());
    }

    [Fact]
    public async Task On_sqlite_an_app_table_named_like_vetoables_stops_startup()
    {
        await using var db = await Db();
        await using var app = App<ClashDb>(db);
        Assert.Contains("'ChangeSets'", Assert.Throws<InvalidOperationException>(() => app.GetRequiredService<SemanticModel>()).Message);
    }
}
