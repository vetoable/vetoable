using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Blazor.Tests;

/// <summary>Sprint 3, T7.2 (ADR 0010): the approvals component with the real core on SQLite.</summary>
public class ApprovalsComponentTests : TestContext
{
    private readonly Shop _shop = new(autoApply: false);

    public ApprovalsComponentTests() => Services.AddFallbackServiceProvider(_shop.Services);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _shop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.Dispose(disposing);
    }

    private void SignIn(string user, bool agent = false)
    {
        var auth = this.AddTestAuthorization();
        auth.SetAuthorized(user);
        var claims = new List<Claim> { new("sub", user), new("scp", "vetoable") };
        if (agent) claims.Add(new Claim("act", "{\"sub\":\"agent:refunds\"}"));
        auth.SetClaims(claims.ToArray());
    }

    private async Task<ChangeSet> ProposeRefund() =>
        await _shop.Vetoable.ProposeAsync(_shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 20m, reason = "damaged" }),
            Principal.Human("jordan"), InitiatorKind.Human);

    [Fact]
    public void It_is_obsolete_before_v0_1_the_windows_are_the_approvals_ui() => // ADR 0022
        Assert.Contains("VetoableInbox", Assert.Single(typeof(VetoableApprovals).GetCustomAttributes(typeof(ObsoleteAttribute), false).Cast<ObsoleteAttribute>()).Message);

    [Fact]
    public void Nobody_signed_in_sees_nothing()
    {
        this.AddTestAuthorization();
        Assert.Contains("Sign in", RenderComponent<VetoableApprovals>().Markup);
    }

    [Fact]
    public async Task An_agent_token_is_not_a_person()
    {
        await ProposeRefund();
        SignIn("priya", agent: true);
        Assert.Contains("Sign in", RenderComponent<VetoableApprovals>().Markup);
    }

    [Fact]
    public async Task An_approver_sees_the_diff_and_approves_one_of_two()
    {
        var cs = await ProposeRefund();
        SignIn("priya");
        var ui = RenderComponent<VetoableApprovals>();
        Assert.Contains("refunds.issue", ui.Markup);
        Assert.Contains("0 of 2 approvals", ui.Markup);
        Assert.NotEmpty(ui.FindAll("tr.vetoable-added"));  // the new refund row
        Assert.Contains("Refund 20 for order 1049", ui.Markup); // the planned email
        ui.Find("button.vetoable-approve").Click();
        Assert.Contains("1 of 2 approvals", ui.Markup);
        Assert.Empty(ui.FindAll("button.vetoable-approve")); // decided: no second vote
        Assert.Equal(1, (await _shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!.ApproveCount);
    }

    [Fact]
    public async Task The_author_may_withdraw_but_never_approve()
    {
        await ProposeRefund();
        SignIn("jordan");
        var ui = RenderComponent<VetoableApprovals>();
        Assert.Empty(ui.FindAll("button.vetoable-approve"));
        ui.Find("button.vetoable-withdraw").Click();
        Assert.Contains("Nothing waits", ui.Markup);
    }

    [Fact]
    public async Task A_rejection_keeps_the_reason_for_people_and_the_list_moves_on()
    {
        var cs = await ProposeRefund();
        SignIn("priya");
        var ui = RenderComponent<VetoableApprovals>();
        Assert.Contains("the agent is only told", ui.Markup);
        ui.Find("textarea.vetoable-reason").Change("needs a photo");
        ui.Find("button.vetoable-reject").Click();
        Assert.Contains("Nothing waits", ui.Markup);
        var stored = await _shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default);
        Assert.Equal((ChangeSetStatus.Rejected, "needs a photo"), (stored!.Status, stored.StatusReason));
    }

    [Fact]
    public async Task A_refusal_is_shown_next_to_the_change()
    {
        await ProposeRefund();
        SignIn("priya");
        var ui = RenderComponent<VetoableApprovals>();
        _shop.Auth.NoApprove.Add("priya"); // rights changed while the page was open
        ui.Find("button.vetoable-approve").Click();
        Assert.Contains("may not approve", ui.Find(".vetoable-error").TextContent);
    }

    [Fact]
    public async Task Changes_to_records_one_may_not_read_are_counted_and_block_the_approval()
    {
        await ProposeRefund();
        _shop.Auth.Hidden.Add("priya:Refund");
        SignIn("priya");
        var ui = RenderComponent<VetoableApprovals>();
        Assert.NotNull(ui.Find(".vetoable-hidden"));
        Assert.Empty(ui.FindAll("button.vetoable-approve"));
        Assert.DoesNotContain("damaged", ui.Find("table.vetoable-diff").TextContent);
    }

    [Fact]
    public async Task Apply_and_undo_from_the_list()
    {
        var cs = await ProposeRefund();
        await _shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("priya"));
        await _shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"));
        SignIn("marcus");
        var ui = RenderComponent<VetoableApprovals>(p => p.Add(x => x.Statuses, [ChangeSetStatus.Approved, ChangeSetStatus.Applied]));
        ui.Find("button.vetoable-apply").Click();
        // The action runs on its own pool thread (ADR 0018 N5): the click returns before the run ends.
        ui.WaitForAssertion(() => Assert.Contains("Applied", ui.Markup), TimeSpan.FromSeconds(10));
        ui.Find("button.vetoable-undo").Click(); // a refund sent an email: no database undo without a declared Undo
        ui.WaitForAssertion(() => Assert.Contains("can't be taken back automatically", ui.Find(".vetoable-error").TextContent), TimeSpan.FromSeconds(10));
    }
}
