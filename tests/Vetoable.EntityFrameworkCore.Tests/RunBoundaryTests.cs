using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>An action that tries to step out of its own run by the way Vetoable itself uses for the authorizer (ADR 0029 §8).</summary>
public sealed class StepOutService(ShopDb db)
{
    public static bool SteppedOut, StillInARun;

    [AgentAction("orders.step_out", Description = "Tries to leave its run")]
    public async Task StepOut(int orderId, CancellationToken ct)
    {
        try { SteppedOut = await RunBoundary.OutsideAsync(() => Task.FromResult(VetoableRun.Current is null)); }
        finally { StillInARun = VetoableRun.Current is not null; }
        (await db.Orders.FindAsync([orderId], ct))!.Status = "OnHold";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0029 §8: the way out of a run that the in-transaction rights check uses is not for application code. No public type
/// names it, the app's container does not hold it, and it refuses while an action is running.
/// </summary>
public class RunBoundaryTests
{
    [Fact]
    public void No_public_type_or_member_of_the_library_gives_a_way_out_of_a_run()
    {
        var assemblies = new[] { typeof(ChangeSetService).Assembly, typeof(IChangeSetStore).Assembly, typeof(VetoableRun).Assembly };
        Assert.DoesNotContain(assemblies.SelectMany(a => a.GetExportedTypes()), t => t.Name.Contains("RunBoundary", StringComparison.Ordinal));
        Assert.False(typeof(RunBoundary).IsVisible);
        var exposed = typeof(ChangeSetService).GetMembers().Where(m => m.Name.Contains("OutsideRun", StringComparison.Ordinal)).ToList(); // public members only
        Assert.Empty(exposed);
        Assert.DoesNotContain(typeof(ChangeSetService).GetConstructors().SelectMany(c => c.GetParameters()), p => p.Name!.Contains("boundary", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(typeof(VetoableRun).GetMethods().Where(m => m.IsPublic), m => m.Name.StartsWith("Leave", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_in_the_apps_container_is_the_way_out()
    {
        var services = new ServiceCollection();
        services.AddDbContext<ShopDb>();
        services.AddVetoable<ShopDb>();
        Assert.DoesNotContain(services, d => d.ServiceType.Name.Contains("RunBoundary", StringComparison.Ordinal) || d.ImplementationType?.Name.Contains("RunBoundary", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(services, d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericArguments().Any(a => a == typeof(Task<bool>))); // no delegate of that shape either
    }

    [Fact]
    public async Task An_action_that_calls_it_is_refused_and_stays_inside_its_run()
    {
        (StepOutService.SteppedOut, StepOutService.StillInARun) = (false, false);
        await using var shop = new Shop(extra: s => s.AddScoped<StepOutService>(), configureVetoable: v => v.AddActions<StepOutService>());
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.step_out", new { orderId = 1048 }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("cannot step outside its own run", ex.Message);
        Assert.False(StepOutService.SteppedOut);
        Assert.True(StepOutService.StillInARun); // the guards of the run still saw it
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
        Assert.Empty(await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default));
    }
}
