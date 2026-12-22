using Microsoft.Data.Sqlite;
using Microsoft.Playwright;

namespace Vetoable.E2E.Tests;

/// <summary>Sprint 4, T9.4: the Priya scenario, stale, rejection and undo, clicked in a real browser on the running demo.</summary>
public sealed class BrowserScenarioTests(DemoApp app) : IClassFixture<DemoApp>
{
    private static ILocator Change(IPage page, Guid id) => page.Locator($"section.vetoable-change[data-id='{id}']");

    private static async Task Expect(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 60 && !await condition(); i++) await Task.Delay(200);
        Assert.True(await condition(), what);
    }

    [Fact]
    public async Task Priya_asks_Nora_and_Marcus_approve_in_the_browser_and_it_is_applied()
    {
        var id = await app.Ask("priya", "refund 600 for order 10250, it arrived damaged"); // over $500: two people (RefundApprovalPolicy)

        var priya = await app.Approvals("priya");
        Assert.Equal(0, await Change(priya, id).Locator("button.vetoable-approve").CountAsync()); // the author never approves
        Assert.Equal(1, await Change(priya, id).Locator("button.vetoable-withdraw").CountAsync());

        var nora = await app.Approvals("nora");
        var change = Change(nora, id);
        Assert.Contains("refunds.issue", await change.InnerTextAsync());
        Assert.Contains("Refund", await change.Locator("table.vetoable-diff").InnerTextAsync());
        var effects = await change.Locator("ul.vetoable-effects").InnerTextAsync(); // the planned email, as people read it (EffectText)
        Assert.Contains("refund of $600.00", effects);
        Assert.DoesNotContain("{{", effects);
        await change.Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => (await change.InnerTextAsync()).Contains("1 of 2 approvals"), "Nora's approval counted");

        var marcus = await app.Approvals("marcus");
        await Change(marcus, id).Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => await app.Status(id) == "Applied", "applied after Marcus");
    }

    [Fact]
    public async Task A_reviewer_rejects_with_a_reason_typed_in_the_browser()
    {
        var id = await app.Ask("priya", "refund 40 for order 10252");
        var nora = await app.Approvals("nora");
        var change = Change(nora, id);
        await change.Locator("textarea.vetoable-reason").FillAsync("needs a photo of the damage");
        await change.Locator("textarea.vetoable-reason").DispatchEventAsync("change");
        await change.Locator("button.vetoable-reject").ClickAsync();
        await Expect(async () => await app.Status(id) == "Rejected", "rejected");
        await Expect(async () => await Change(nora, id).CountAsync() == 0, "it left the list"); // the page re-renders after the status, not with it
    }

    [Fact]
    public async Task A_change_made_meanwhile_turns_the_approval_into_stale_and_writes_nothing()
    {
        var id = await app.Ask("priya", "refund 530 for order 10253"); // two approvals, so it waits after Nora
        await using (var db = new SqliteConnection($"Data Source={app.DbFile}"))
        {
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE Orders SET RefundedOnOrder = '10' WHERE Id = 10253"; // a clerk in the old screen
            await cmd.ExecuteNonQueryAsync();
        }
        await Change(await app.Approvals("nora"), id).Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => (await Change(await app.Approvals("marcus"), id).CountAsync()) == 1, "visible to Marcus");
        await Change(await app.Approvals("marcus"), id).Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => await app.Status(id) == "Stale", "stale, not applied");
    }

    [Fact]
    public async Task Take_back_from_the_browser_a_refund_that_emailed_says_why_it_cannot()
    {
        var id = await app.Ask("priya", "refund 520 for order 10252");
        await Change(await app.Approvals("nora"), id).Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => await app.Status(id) is "Pending", "one approval");
        var marcus = await app.Approvals("marcus");
        await Change(marcus, id).Locator("button.vetoable-approve").ClickAsync();
        await Expect(async () => await app.Status(id) == "Applied", "applied");

        var jordan = await app.Approvals("jordan");
        await Change(jordan, id).Locator("button.vetoable-undo").ClickAsync();
        await Expect(async () => (await jordan.Locator(".vetoable-error").AllInnerTextsAsync()).Any(t => t.Contains("can't be taken back automatically")), "the reason is shown");
    }
}
