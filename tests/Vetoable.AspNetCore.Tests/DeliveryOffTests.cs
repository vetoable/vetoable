using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests;

public sealed class NoopMailer : IVetoableEffectHandler
{
    public string Kind => "email";
    public Task HandleAsync(OutboxMessage message, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>ADR 0021 §3: effect handlers without background delivery are said at startup and on the change.</summary>
public class DeliveryOffTests
{
    private static async Task<(string? Note, VetoableHealth Health)> Card(bool background)
    {
        await using var shop = new WebShop(b =>
        {
            b.Services.AddSingleton<IVetoableEffectHandler, NoopMailer>();
            if (background) b.Services.AddVetoableBackground<ShopDb>();
        });
        var id = (await shop.Http(shop.Token("jordan")).Send(HttpMethod.Post, "/vetoable/changesets",
            new { action = "refunds.issue", arguments = new { orderId = 1048, amount = 5m, reason = "late" } })).Body.GetProperty("id").GetGuid();
        var card = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"/vetoable/changesets/{id}")).Body;
        var note = card.GetProperty("deliveryNote");
        return (note.ValueKind == System.Text.Json.JsonValueKind.Null ? null : note.GetString(), shop.Services.GetRequiredService<VetoableHealth>());
    }

    [Fact]
    public async Task Handlers_without_background_delivery_degrade_the_health_and_the_change_says_so()
    {
        var (note, health) = await Card(background: false);
        Assert.Equal("Effects will not be sent: background delivery is off.", note);
        Assert.True(health.Degraded);
        Assert.Contains(health.Warnings, w => w.Contains("AddVetoableBackground"));
    }

    [Fact]
    public async Task With_background_delivery_nothing_is_said()
    {
        var (note, health) = await Card(background: true);
        Assert.Null(note);
        Assert.DoesNotContain(health.Warnings, w => w.Contains("AddVetoableBackground"));
    }
}
