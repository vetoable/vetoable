using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// Vetoable creates its tables beside the app's (ADR 0011 §2), once per database: a private in-memory SQLite database is its
/// connection, a shared-cache one is its name, a file is its path. Before the app made its own schema, nothing is created.
/// </summary>
public class VetoableTablesTests
{
    private static ShopDb Db(string connectionString) => new(new DbContextOptionsBuilder<ShopDb>().UseSqlite(connectionString).Options);
    private static ShopDb Db(SqliteConnection connection) => new(new DbContextOptionsBuilder<ShopDb>().UseSqlite(connection).Options);

    [Fact]
    public void One_database_is_one_key()
    {
        using var a = new SqliteConnection("DataSource=:memory:");
        using var b = new SqliteConnection("DataSource=:memory:");
        using (var x = Db(a)) using (var y = Db(b)) using (var z = Db(a))
        {
            Assert.NotEqual(VetoableTables.Key(x), VetoableTables.Key(y)); // two private in-memory databases
            Assert.Equal(VetoableTables.Key(x), VetoableTables.Key(z));
            Assert.StartsWith(typeof(ShopDb).FullName + "|DataSource=:memory:|", VetoableTables.Key(x));
        }
        using (var x = Db("DataSource=file:shop?mode=memory&cache=shared")) using (var y = Db("DataSource=file:shop?mode=memory&Cache = Shared"))
        {
            Assert.Equal(typeof(ShopDb).FullName + "|DataSource=file:shop?mode=memory&cache=shared", VetoableTables.Key(x));
            Assert.Equal(typeof(ShopDb).FullName + "|DataSource=file:shop?mode=memory&Cache = Shared", VetoableTables.Key(y));
        }
        using (var file = Db("Data Source=/tmp/shop.db"))
            Assert.Equal(typeof(ShopDb).FullName + "|Data Source=/tmp/shop.db", VetoableTables.Key(file));
    }

    [Fact]
    public async Task Before_the_app_made_its_schema_nothing_is_created_and_the_message_says_what_to_do()
    {
        // Its own database name: the startup check runs once per database and process.
        await using var connection = new SqliteConnection($"DataSource=file:no-tables-{Guid.NewGuid():N}?mode=memory&cache=shared");
        await connection.OpenAsync();
        var s = new ServiceCollection();
        s.AddDbContext<ShopDb>(o => o.UseSqlite(connection));
        s.AddScoped<HoldService>();
        s.AddVetoable<ShopDb>(v => v.AddActions<HoldService>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
            Assert.False(await VetoableTables.ArePresentAsync(scope.ServiceProvider.GetRequiredService<ShopDb>()));
        var ex = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => sp.GetRequiredService<ChangeSetService>().ProposeAsync(
            sp.GetRequiredService<ActionRegistry>().Call("orders.hold", new { orderId = 1, note = "x" }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Equal("The database has no tables yet: create the app's schema (Migrate or EnsureCreated) before Vetoable's first use.", ex.Message);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }
}
