using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>Renames an order's customer: writes a sensitive field (Order.Customer).</summary>
public sealed class RenameCustomer(ShopDb db)
{
    [AgentAction("customers.rename")]
    public async Task Rename(int orderId, string name, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Customer = name;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>ADR 0016 §14-15 in the component: the diff goes through PersonFieldPolicy and reasons through the safety net.</summary>
public class SensitiveFieldTests : TestContext
{
    private const string NewName = "Nora Quinn-Hale";
    private readonly Shop _shop = new(autoApply: false, extra: s => s.AddScoped<RenameCustomer>(), configureVetoable: v => v.AddActions<RenameCustomer>());

    public SensitiveFieldTests() => Services.AddFallbackServiceProvider(_shop.Services);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _shop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    [Fact]
    public async Task A_person_without_the_sensitive_right_sees_stars_in_the_diff_and_the_reasons()
    {
        var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("customers.rename", new { orderId = 1049, name = NewName }),
            Principal.Human("jordan"), InitiatorKind.Human);
        await _shop.Vetoable.RejectAsync(cs.Id, Principal.Human("marcus"), $"{NewName} is not Bob");
        var auth = this.AddTestAuthorization();
        auth.SetAuthorized("priya");
        auth.SetClaims(new Claim("sub", "priya"), new Claim("scp", "vetoable"));
        var markup = RenderComponent<VetoableApprovals>(p => p.Add(c => c.Statuses, [ChangeSetStatus.Rejected])).Markup;
        Assert.Contains("Order 1049", markup);
        Assert.DoesNotContain(NewName, markup);
        Assert.DoesNotContain("Bob", markup); // the value before, and in the typed reason
        Assert.Contains("***", markup);
    }
}
