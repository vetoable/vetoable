using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>Sprint 3 retro break tests: PeopleView and the component (ADR 0010). A red Holds_ is a hole.</summary>
public class S3PeopleViewBreakTests : TestContext
{
    private readonly Shop _shop = new(autoApply: true);

    public S3PeopleViewBreakTests() => Services.AddFallbackServiceProvider(_shop.Services);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _shop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    private void SignIn(string user)
    {
        var auth = this.AddTestAuthorization();
        auth.SetAuthorized(user);
        auth.SetClaims(new Claim("sub", user), new Claim("scp", "vetoable"));
    }

    [Fact]
    public async Task Holds_effects_do_not_show_data_of_an_entity_the_person_may_not_read()
    {
        // Order.Customer is the customer's name; priya may approve but may not read Order. The refund email names the customer.
        var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 20m, reason = "damaged" }),
            Principal.Human("jordan"), InitiatorKind.Human);
        _shop.Auth.Hidden.Add("priya:Order");
        var view = await PeopleView.ShowAsync(_shop.Auth, Principal.Human("priya"), cs, default, _shop.Vetoable);
        Assert.True(view.HasChangesYouCannotSee);
        Assert.DoesNotContain(view.Effects, e => e.Text.Contains("Bob"));

        SignIn("priya");
        Assert.DoesNotContain("Bob", RenderComponent<VetoableApprovals>().Markup);
    }

    [Fact]
    public async Task Holds_the_newest_applied_change_can_be_taken_back_from_the_list()
    {
        // 201 applied changes: the list reads 200 of them. The undo list must offer the newest.
        ChangeSet last = null!;
        for (var i = 0; i < 201; i++)
        {
            var cs = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call(BuiltInActionNames.UpdateFields,
                new { entity = "Order", key = "1048", fields = new { Region = i % 2 == 0 ? "QC" : "ON" } }), Principal.Human("jordan"), InitiatorKind.Human);
            last = await _shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
            Assert.Equal(ChangeSetStatus.Applied, last.Status);
        }
        SignIn("marcus");
        var ui = RenderComponent<VetoableApprovals>(p => p.Add(x => x.Statuses, [ChangeSetStatus.Applied]));
        Assert.Contains(last.Id.ToString(), ui.Markup);
    }

    [Fact]
    public async Task Holds_an_undo_that_the_database_refuses_shows_an_error_instead_of_breaking_the_circuit()
    {
        var del = await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("orders.delete", new { orderId = 1048, loadRefunds = false }),
            Principal.Human("jordan"), InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await _shop.Vetoable.ApproveAsync(del.Id, Principal.Human("priya"))).Status);
        _shop.Query(db => { db.Orders.Add(new Order { Id = 1048, Customer = "New", Paid = 1m }); return db.SaveChanges(); }); // key taken again
        SignIn("marcus");
        var ui = RenderComponent<VetoableApprovals>(p => p.Add(x => x.Statuses, [ChangeSetStatus.Applied]));
        var ex = Record.Exception(() => ui.Find($"section[data-id='{del.Id}'] button.vetoable-undo").Click());
        Assert.True(ex is null, $"{ex?.GetType().Name}: {ex?.Message}");
        ui.WaitForAssertion(() => Assert.NotEmpty(ui.FindAll(".vetoable-error")), TimeSpan.FromSeconds(10)); // the run ends on its own thread (ADR 0018 N5)
    }
}
