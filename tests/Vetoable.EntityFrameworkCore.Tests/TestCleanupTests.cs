using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>The cleanup's long timeout (a CI flake on a loaded machine): the variable when set, else 120 s, on the commands.</summary>
public class TestCleanupTests
{
    [Fact]
    public void The_cleanup_timeout_is_the_variable_else_120_seconds_and_is_set_on_the_database()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), TestCleanup.Parse(null));
        Assert.Equal(TimeSpan.FromSeconds(120), TestCleanup.Parse("soon"));
        Assert.Equal(TimeSpan.FromSeconds(300), TestCleanup.Parse("300"));
        using var db = new ShopDb(new DbContextOptionsBuilder<ShopDb>().UseSqlite("Data Source=:memory:").Options);
        Assert.Equal((int)TestCleanup.Timeout.TotalSeconds, db.Database.ForCleanup().GetCommandTimeout());
    }
}
