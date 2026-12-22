using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

public sealed class FineTimeActions(ShopDb db)
{
    /// <summary>A time with 100-ns ticks, as Linux clocks give (macOS gives microseconds: CI found this, sprint 4).</summary>
    [AgentAction("t.ship_at")]
    public async Task ShipAt(long ticks, CancellationToken ct)
    {
        db.Shipments.Add(new Shipment { OrderId = 1048, CreatedAt = new DateTimeOffset(ticks, TimeSpan.Zero) });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>A column that keeps time less precisely than .NET is not a refusal: people are shown the stored value.</summary>
[Collection("db")]
public class TimePrecisionTests(Databases dbs)
{
    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_time_with_100ns_ticks_is_applied_and_shown_as_the_database_keeps_it(Provider p)
    {
        await using var shop = new Shop(true, useDatabase: dbs.Fresh(p), extra: s => s.AddScoped<FineTimeActions>(), configureVetoable: v => v.AddActions<FineTimeActions>());
        var ticks = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero).Ticks + 1_234_567; // .1234567 s
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("t.ship_at", new { ticks }), Principal.Human("jordan"), InitiatorKind.Human);
        var shown = cs.Diff.Changes.Single(c => c.Entity == "Shipment").Fields.Single(f => f.Field == "CreatedAt").After!;
        var stored = shop.Query(db => db.Shipments.ToList()); // dry run: nothing stored
        Assert.Empty(stored);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"))).Status);
        var kept = shop.Query(db => db.Shipments.Single().CreatedAt);
        Assert.Equal(kept.ToString("O"), DateTimeOffset.Parse(shown).ToString("O")); // shown = what the database keeps
        if (p == Provider.Postgres) Assert.EndsWith(".1234560+00:00", shown); // cut to microseconds
    }

    [Fact]
    public async Task The_tape_gives_whole_microseconds()
    {
        await using var shop = new Shop(true);
        using var scope = shop.Services.CreateScope();
        var t = scope.ServiceProvider.GetRequiredService<IVetoableValues>();
        for (var i = 0; i < 50; i++) Assert.Equal(0, t.UtcNow().Ticks % TimeSpan.TicksPerMicrosecond);
    }
}
