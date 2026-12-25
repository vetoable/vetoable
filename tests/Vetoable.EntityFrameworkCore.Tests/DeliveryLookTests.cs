using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>Keeps what it was asked to send, in order.</summary>
public sealed class KeptEmails : IVetoableEffectHandler
{
    public ConcurrentQueue<string> Sent { get; } = new();
    public string Kind => "email";
    public Task HandleAsync(OutboxMessage message, CancellationToken ct) { Sent.Enqueue(message.Description); return Task.CompletedTask; }
}

/// <summary>
/// One look of the background delivery (ADR 0005 §2): a pass delivers only the earliest waiting row of a suggestion, and a look goes
/// on pass after pass until one delivers nothing, so an applied suggestion's events and its email go out in one look.
/// </summary>
public class DeliveryLookTests
{
    private static Shop Start(KeptEmails emails) =>
        new(extra: s => { s.AddSingleton<IVetoableEffectHandler>(emails); s.AddVetoableBackground<ShopDb>(); });

    private static VetoableDispatcher<ShopDb> Dispatcher(Shop shop) => new(shop.Services.GetRequiredService<IServiceScopeFactory>(),
        shop.Services.GetRequiredService<IVetoableClock>(), shop.Services.GetRequiredService<VetoableBackgroundOptions>());

    private static async Task Refund(Shop shop)
    {
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "damaged" }), Principal.Human("sam"), InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"))).Status);
    }

    private static List<string> States(Shop shop) => shop.Query(db => db.Set<OutboxRow>().AsNoTracking().OrderBy(o => o.Position).Select(o => o.State).ToList());

    [Fact]
    public async Task One_look_delivers_every_waiting_row_of_a_suggestion_and_says_how_many()
    {
        var emails = new KeptEmails();
        await using var shop = Start(emails);
        await Refund(shop);
        var waiting = States(shop);
        Assert.True(waiting.Count > 1, "the suggestion's events come before its email");
        Assert.All(waiting, s => Assert.Equal(OutboxState.Pending, s));

        Assert.Equal(waiting.Count, await Dispatcher(shop).DispatchUntilQuietAsync(default));
        Assert.Equal(["Refund 5 for order 1048 to Sam"], emails.Sent);
        Assert.All(States(shop), s => Assert.Equal(OutboxState.Done, s));

        Assert.Equal(0, await Dispatcher(shop).DispatchUntilQuietAsync(default)); // nothing waits: the look ends with its first pass
        Assert.Single(emails.Sent);
    }

    [Fact]
    public async Task One_pass_delivers_only_the_earliest_row_so_the_email_waits_behind_the_events()
    {
        var emails = new KeptEmails();
        await using var shop = Start(emails);
        await Refund(shop);
        var rows = States(shop).Count;
        Assert.Equal(1, await Dispatcher(shop).DispatchOnceAsync(default));
        Assert.Empty(emails.Sent);
        Assert.Equal(rows - 1, States(shop).Count(s => s == OutboxState.Pending));
    }

    [Fact]
    public async Task A_look_that_is_cancelled_before_it_starts_delivers_nothing()
    {
        var emails = new KeptEmails();
        await using var shop = Start(emails);
        await Refund(shop);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.Equal(0, await Dispatcher(shop).DispatchUntilQuietAsync(stopped.Token));
        Assert.Empty(emails.Sent);
        Assert.All(States(shop), s => Assert.Equal(OutboxState.Pending, s));
    }

    [Fact]
    public async Task Startup_warns_once_when_a_handler_is_registered_and_the_background_delivery_is_not()
    {
        static Task StartLog(Shop shop) => shop.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<VetoableStartupLog>().Single().StartAsync(default);
        const string said = "Effects will not be sent: background delivery is off. Effect handlers are registered, but AddVetoableBackground is not (ADR 0021 §3).";

        await using var off = new Shop(extra: s => s.AddSingleton<IVetoableEffectHandler>(new KeptEmails()));
        await StartLog(off);
        await StartLog(off); // a host that starts its services again says it once
        Assert.Single(off.Services.GetRequiredService<VetoableHealth>().Warnings, w => w == said);

        await using var on = Start(new KeptEmails());
        await StartLog(on);
        Assert.DoesNotContain(on.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("background delivery is off"));

        await using var nothingToSend = new Shop(); // no handler: nothing that could fail to go out
        await StartLog(nothingToSend);
        Assert.DoesNotContain(nothingToSend.Services.GetRequiredService<VetoableHealth>().Warnings, w => w.Contains("background delivery is off"));
    }
}
