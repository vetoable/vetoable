using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// The sprint 2 retro's break tests of the per-change stream, ported to the shared stream /vetoable/events when that one was
/// removed (ADR 0022): the same two holes must stay shut.
/// </summary>
public class EventsStreamBreakTests
{
    private static ChangeSetService Service(WebShop shop) => shop.Services.GetRequiredService<ChangeSetService>();

    private static ActionCall Refund(WebShop shop, decimal amount) =>
        shop.Services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount, reason = "x" });

    private static async Task<long> Head(WebShop shop) =>
        (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)).Select(a => a.Seq).DefaultIfEmpty().Max();

    [Fact]
    public async Task A_change_an_agent_made_alone_is_not_streamed_to_a_person_with_the_agents_id()
    {
        await using var shop = new WebShop();
        shop.Users.Roles["agent:refunds"] = ["support"]; // the host's directory knows the agent (it is asked by id, as for people)
        await using var impostor = await SseReader.Ready(shop, "agent:refunds"); // a PERSON whose sub is "agent:refunds"
        var cs = await Service(shop).ProposeAsync(Refund(shop, 5m), Principal.Agent("agent:refunds"), InitiatorKind.Agent);
        await Service(shop).RejectAsync(cs.Id, Principal.Human("priya"), "no");
        Assert.Empty(await impostor.EventsUntil(await Head(shop)));
        await using var late = await SseReader.Ready(shop, "agent:refunds", lastEventId: "0"); // nor from the backlog
        Assert.Empty(await late.EventsUntil(await Head(shop)));
    }

    [Fact]
    public async Task An_approver_who_lost_the_right_stops_hearing()
    {
        await using var shop = new WebShop();
        var cs = await Service(shop).ProposeAsync(Refund(shop, 20m), Principal.Human("jordan"), InitiatorKind.Human);
        await using var marcus = await SseReader.Ready(shop, "marcus");
        shop.Users.Roles["marcus"].Clear(); // marcus is no longer a manager
        await Service(shop).RejectAsync(cs.Id, Principal.Human("priya"), "reason only approvers should read");
        Assert.Empty(await marcus.EventsUntil(await Head(shop)));
        Assert.DoesNotContain("reason only approvers should read", marcus.Raw);
    }
}
