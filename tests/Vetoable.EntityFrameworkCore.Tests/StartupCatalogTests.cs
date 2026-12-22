using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0004 §5 on SQLite: before the first run Vetoable reads the database's own catalog. A trigger or a foreign-key action on
/// the app's tables that the model does not know would change data a change does not show, so nothing starts until it is
/// declared; what is outside the app's tables is not its business.
/// </summary>
public class StartupCatalogTests
{
    /// <summary>A shop on its own in-memory database (the startup check runs once per database), prepared by <paramref name="sql"/>.</summary>
    private static async Task<(Shop Shop, SqliteConnection Db)> ShopWith(string sql, Action<VetoableBuilder>? declare = null)
    {
        var db = new SqliteConnection($"DataSource=file:startup-{Guid.NewGuid():N}?mode=memory&cache=shared");
        await db.OpenAsync();
        var shop = new Shop(useDatabase: o => o.UseSqlite(db), configureVetoable: declare);
        await using (var cmd = db.CreateCommand()) { cmd.CommandText = sql; await cmd.ExecuteNonQueryAsync(); }
        return (shop, db);
    }

    private static Task<ChangeSet> Propose(Shop shop) =>
        shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "x" }), Principal.Human("jordan"), InitiatorKind.Human);

    private static async Task<string> Refusal(string sql, Action<VetoableBuilder>? declare = null)
    {
        var (shop, db) = await ShopWith(sql, declare);
        await using (shop) await using (db)
            return (await Assert.ThrowsAsync<InvalidOperationException>(() => Propose(shop))).Message;
    }

    [Fact]
    public async Task An_undeclared_trigger_on_an_app_table_stops_vetoable_and_says_how_to_declare_it()
    {
        var message = await Refusal("CREATE TRIGGER stamp AFTER UPDATE ON Orders BEGIN SELECT 1; END;");
        Assert.StartsWith("Vetoable will not start: these database features change data that a change would not show.", message);
        Assert.Contains("trigger stamp on Orders (declare it with MarkTriggerSafe(\"Orders\", writes: ...))", message);
    }

    [Fact]
    public async Task A_declared_trigger_is_still_refused_on_sqlite_which_cannot_count_its_writes()
    {
        var message = await Refusal("CREATE TRIGGER stamp AFTER UPDATE ON Orders BEGIN SELECT 1; END;", v => v.MarkTriggerSafe("Orders"));
        Assert.Contains("trigger stamp on Orders: SQLite cannot count the rows a declared trigger writes; not supported", message);
        Assert.DoesNotContain("declare it", message);
    }

    [Fact]
    public async Task A_cascade_from_a_table_the_model_does_not_have_stops_vetoable()
    {
        var message = await Refusal("CREATE TABLE Extra (Id INTEGER PRIMARY KEY, OrderId INTEGER REFERENCES Orders(Id) ON DELETE CASCADE);");
        Assert.Contains("foreign key Extra#0 from Extra to Orders with CASCADE/NO ACTION that the model does not know", message);
        Assert.DoesNotContain("Refunds", message); // the model's own cascade (a refund goes with its order) is known
    }

    [Fact]
    public async Task Triggers_and_cascades_outside_the_apps_tables_are_not_its_business()
    {
        var (shop, db) = await ShopWith("""
            CREATE TABLE Log (Id INTEGER PRIMARY KEY, Note TEXT);
            CREATE TABLE LogLine (Id INTEGER PRIMARY KEY, LogId INTEGER REFERENCES Log(Id) ON DELETE CASCADE);
            CREATE TRIGGER keep AFTER INSERT ON Log BEGIN SELECT 1; END;
            CREATE TABLE Plain (Id INTEGER PRIMARY KEY, OrderId INTEGER REFERENCES Orders(Id));
            """);
        await using (shop) await using (db)
            Assert.Equal(ChangeSetStatus.Pending, (await Propose(shop)).Status);
    }
}
