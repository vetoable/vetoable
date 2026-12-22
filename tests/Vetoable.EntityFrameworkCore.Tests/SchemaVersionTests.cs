using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Review B-3 and ADR 0025: a schema Vetoable cannot upgrade stops it with a plain message, not an SQL error on the first list.</summary>
public class SchemaVersionTests
{
    private static readonly Principal Jordan = Principal.Human("jordan");

    [Fact]
    public async Task Tables_are_created_with_this_versions_stamp_and_work()
    {
        await using var shop = new Shop();
        Assert.Equal(VetoableSchemaRow.Current, shop.Query(db => db.Set<VetoableSchemaRow>().Single(r => r.Id == 1).Version));
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" }), Jordan, InitiatorKind.Human);
    }

    [Theory]
    [InlineData(0, "schema version 0")]
    [InlineData(null, "schema version none")]
    public async Task A_pre_release_stamp_or_none_is_a_plain_message_on_first_use(int? version, string says)
    {
        await using var shop = new Shop();
        shop.Query(db => version is { } v
            ? db.Set<VetoableSchemaRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, v))
            : db.Set<VetoableSchemaRow>().ExecuteDelete());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" }), Jordan, InitiatorKind.Human));
        Assert.Contains("pre-release build", ex.Message);
        Assert.Contains(says, ex.Message);
        Assert.Contains("export it first", ex.Message);
        Assert.DoesNotContain("drop", ex.Message, StringComparison.OrdinalIgnoreCase); // never a word that loses the audit log
        Assert.Equal(version, shop.Query(db => db.Set<VetoableSchemaRow>().Select(r => (int?)r.Version).SingleOrDefault()));
    }

    [Fact]
    public async Task The_startup_check_stops_the_app_on_a_pre_release_stamp_and_lets_a_current_one_start()
    {
        await using var shop = new Shop();
        var check = new VetoableSchemaCheck<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>());
        await check.StartAsync(default);
        shop.Query(db => db.Set<VetoableSchemaRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, 0)));
        Assert.Contains("pre-release build", (await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(default))).Message);
    }

    [Fact]
    public void The_one_line_registers_the_startup_check() =>
        Assert.Contains(new ServiceCollection().AddVetoable<ShopDb>(), d => d.ImplementationType == typeof(VetoableSchemaCheck<ShopDb>));
}
