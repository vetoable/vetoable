using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>Sprint 3 retro S3-9: the approve button respects row scope (Priya sees only ON orders).</summary>
public class RowScopeButtonTests : TestContext
{
    private readonly Shop _shop = new(autoApply: false, configureVetoable: v =>
        v.AddRowScope<Order>(who => who.Id == "priya" ? o => o.Region == "ON" : o => true));

    public RowScopeButtonTests() => Services.AddFallbackServiceProvider(_shop.Services);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _shop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    [Fact]
    public async Task No_approve_button_for_a_change_to_rows_outside_ones_scope()
    {
        await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 5m, reason = "x" }), // 1049 is QC
            Principal.Human("jordan"), InitiatorKind.Human);
        var auth = this.AddTestAuthorization();
        auth.SetAuthorized("priya");
        auth.SetClaims(new Claim("sub", "priya"), new Claim("scp", "vetoable"));
        var ui = RenderComponent<VetoableApprovals>();
        Assert.DoesNotContain("refunds.issue", ui.Markup); // one who cannot see every row cannot decide it, and does not read it (ADR 0006)
        Assert.Empty(ui.FindAll("button.vetoable-approve"));
    }
}
