using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// "Tables exist" is remembered per database. A named shared-cache SQLite database (the sandbox's per-visitor database) is one
/// database for every connection: remembering it per connection object would add an entry for every DbContext, forever.
/// </summary>
public sealed class TablesKeyTests
{
    private static ShopDb Db(string connection) => new(new DbContextOptionsBuilder<ShopDb>().UseSqlite(connection).Options);

    [Fact]
    public void A_shared_cache_memory_database_is_one_entry_whatever_the_connection()
    {
        var name = $"Data Source=k{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        using var a = Db(name);
        using var b = Db(name);
        Assert.Equal(VetoableTables.Key(a), VetoableTables.Key(b));
        var uri = $"Data Source=file:k{Guid.NewGuid():N}?mode=memory&cache=shared";
        using var c = Db(uri);
        using var d = Db(uri);
        Assert.Equal(VetoableTables.Key(c), VetoableTables.Key(d));
    }

    [Fact]
    public void A_private_memory_database_is_its_connection()
    {
        using var a = Db("Data Source=:memory:");
        using var b = Db("Data Source=:memory:");
        Assert.NotEqual(VetoableTables.Key(a), VetoableTables.Key(b));
    }
}
