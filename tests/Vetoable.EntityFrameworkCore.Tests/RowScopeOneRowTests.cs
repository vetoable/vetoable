using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0016 §2: may this person see this one row, as it is now - the record badge and history ask it.</summary>
public class RowScopeOneRowTests
{
    [Fact]
    public async Task A_row_is_seen_only_inside_the_scope_and_a_missing_or_malformed_one_is_outside_it()
    {
        await using var shop = new Shop(configureVetoable: v => v.AddRowScope<Order>(p => o => o.Region == "ON"));
        var rows = shop.Services.GetRequiredService<IRowScopeCheck>();
        var jordan = Principal.Human("jordan");
        Assert.True(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "1048"), default));   // ON
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "1049"), default));  // QC
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "9999"), default));  // not there
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Order", "abc"), default));   // not a key of Order
        Assert.True(await rows.CanSeeRowAsync(jordan, new RecordRef("Refund", "1"), default));     // no scope declared on Refund
        Assert.False(await rows.CanSeeRowAsync(jordan, new RecordRef("Nope", "1"), default));      // no such entity: not visible, never "nothing to hide"
    }
}
