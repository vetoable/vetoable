// The SQLite cases of tests/Vetoable.Matrix.Tests/CurrentValuesOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>ADR 0016 §5: a row now, formatted exactly as the diff's "before", on SQLite, PostgreSQL and SQL Server.</summary>
[Collection("sqlite-db")]
public class CurrentValuesOnEveryProvider(Databases dbs)
{
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Now_equals_before_until_the_data_moves(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 12.5m, reason = "late" }),
            Principal.Human("jordan"), InitiatorKind.Human);
        var order = cs.Diff.Changes.Single(c => c.Entity == "Order");
        var current = shop.Services.GetRequiredService<ICurrentValues>();
        var now = await current.ReadAsync(new RecordRef("Order", order.Key), default);
        Assert.NotNull(now);
        Assert.All(order.Fields, f => Assert.Equal(f.Before, now![f.Field])); // same formatting as the diff: nothing "moved"

        shop.Query(db => db.Orders.Where(o => o.Id == 1049).ExecuteUpdate(s => s.SetProperty(o => o.Refunded, 30.25m)));
        var moved = await current.ReadAsync(new RecordRef("Order", order.Key), default);
        Assert.NotEqual(order.Fields.Single(f => f.Field == "Refunded").Before, moved!["Refunded"]);
        Assert.Equal("30.25", moved["Refunded"]);
        Assert.Null(await current.ReadAsync(new RecordRef("Order", "9999"), default));
        Assert.Null(await current.ReadAsync(new RecordRef("Order", "abc"), default));
        Assert.Null(await current.ReadAsync(new RecordRef("Nope", "1"), default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_composite_key_is_read_by_its_parts(Provider p)
    {
        await using var shop = new Shop(autoApply: true, useDatabase: dbs.Fresh(p));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("roles.grant", new { userId = "a,b", role = "c" }), Principal.Human("jordan"), InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        var now = await shop.Services.GetRequiredService<ICurrentValues>().ReadAsync(new RecordRef("UserRole", @"a\,b,c"), default);
        Assert.Equal(("a,b", "c"), (now!["UserId"], now["Role"]));
    }
}
