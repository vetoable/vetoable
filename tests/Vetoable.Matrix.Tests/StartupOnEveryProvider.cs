using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

/// <summary>ADR 0004 §5: the catalog check and the canary, before the first run (A10, A15, A17, G2).</summary>
[Collection("db")]
public class StartupOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");

    private static void Sql(Shop shop, string sql) => shop.Query(db => db.Database.ExecuteSqlRaw(sql));

    private static Task<ChangeSet> First(Shop shop) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human);

    private static void AuditTable(Shop shop) => Sql(shop, "CREATE TABLE \"OrderAudit\" (\"OrderId\" int, \"Status\" varchar(50))");

    private static void Trigger(Shop shop, Provider p)
    {
        switch (p)
        {
            case Provider.Postgres:
                Sql(shop, "CREATE FUNCTION audit_order() RETURNS trigger AS $$ BEGIN INSERT INTO \"OrderAudit\" VALUES (NEW.\"Id\", NEW.\"Status\"); RETURN NEW; END $$ LANGUAGE plpgsql");
                Sql(shop, "CREATE TRIGGER audit AFTER UPDATE ON \"Orders\" FOR EACH ROW EXECUTE FUNCTION audit_order()");
                break;
            case Provider.SqlServer:
                Sql(shop, "CREATE TRIGGER audit ON \"Orders\" AFTER UPDATE AS INSERT INTO \"OrderAudit\" SELECT \"Id\", \"Status\" FROM inserted");
                break;
            default:
                Sql(shop, "CREATE TRIGGER audit AFTER UPDATE ON \"Orders\" BEGIN INSERT INTO \"OrderAudit\" VALUES (NEW.\"Id\", NEW.\"Status\"); END");
                break;
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Undeclared_trigger_stops_startup_A10(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        AuditTable(shop);
        Trigger(shop, p);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => First(shop));
        Assert.Contains("trigger audit on Orders", ex.Message);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task Declared_trigger_is_shown_and_expected_A10(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p), configureVetoable: v => v.MarkTriggerSafe("Orders", "OrderAudit"));
        AuditTable(shop);
        Trigger(shop, p);
        var cs = await First(shop);
        Assert.Contains(cs.Diff.Effects, e => e.Kind == "trigger" && e.Description.Contains("OrderAudit"));
    }

    [Fact]
    public async Task Trigger_that_writes_more_than_declared_is_caught_by_the_fact_check()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.Postgres), configureVetoable: v => v.MarkTriggerSafe("Orders", "SomethingElse"));
        AuditTable(shop);
        Trigger(shop, Provider.Postgres);
        Assert.Contains("OrderAudit", (await Assert.ThrowsAnyAsync<VetoableException>(() => First(shop))).Message);
    }

    [Fact]
    public async Task Declared_trigger_on_SQLite_is_not_supported_A10b()
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(Provider.Sqlite), configureVetoable: v => v.MarkTriggerSafe("Orders", "OrderAudit"));
        AuditTable(shop);
        Trigger(shop, Provider.Sqlite);
        Assert.Contains("SQLite cannot count", (await Assert.ThrowsAsync<InvalidOperationException>(() => First(shop))).Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Cascade_the_model_does_not_know_stops_startup_A17(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        Sql(shop, "CREATE TABLE \"Notes\" (\"Id\" int PRIMARY KEY, \"OrderId\" int REFERENCES \"Orders\"(\"Id\") ON DELETE CASCADE)");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => First(shop));
        Assert.Contains("Notes", ex.Message);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Plain_foreign_keys_from_other_tables_are_fine(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        Sql(shop, "CREATE TABLE \"Notes\" (\"Id\" int PRIMARY KEY, \"OrderId\" int REFERENCES \"Orders\"(\"Id\"))");
        Assert.Equal(ChangeSetStatus.Pending, (await First(shop)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Canary_passes_and_health_is_clean_G2(Provider p)
    {
        await using var shop = new Shop(useDatabase: dbs.Fresh(p));
        await First(shop);
        Assert.False(shop.Services.GetRequiredService<VetoableHealth>().Degraded);
    }
}
