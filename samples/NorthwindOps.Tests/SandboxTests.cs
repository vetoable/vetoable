using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NorthwindOps;
using Vetoable;

namespace NorthwindOps.Tests;

/// <summary>Sprint 5 sandbox: a complaint, saved by the shop's own code, starts the agent, which only proposes.</summary>
public sealed class SandboxTests : IAsyncLifetime
{
    private readonly string _db = $"Data Source=file:sb{Guid.NewGuid():N}?mode=memory&cache=shared";
    private SqliteConnection _keepAlive = null!;
    private WebApplicationFactory<Program> _app = null!;

    public Task InitializeAsync()
    {
        _keepAlive = new SqliteConnection(_db);
        _keepAlive.Open();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:ops", _db));
        _app.CreateClient().Dispose();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() { await _app.DisposeAsync(); await _keepAlive.DisposeAsync(); }

    [Fact]
    public async Task A_complaint_starts_the_agent_for_Sam_and_it_proposes_a_refund_that_waits_for_people()
    {
        using (var scope = _app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ComplaintService>().File(10249, 30m, "Two cups were broken.", default);

        var store = _app.Services.GetRequiredService<IChangeSetStore>();
        ChangeSet? cs = null;
        for (var i = 0; i < 100 && cs is null; i++)
        {
            cs = (await store.ListAsync([ChangeSetStatus.Pending], 10, default)).SingleOrDefault();
            if (cs is null) await Task.Delay(100);
        }
        Assert.NotNull(cs);
        Assert.Equal((InitiatorKind.Event, "priya via agent:assistant"), (cs!.Initiator, cs.Author.AuditId));
        Assert.Contains(cs.Diff.Changes, c => c.Entity == "Refund" && c.Fields.Any(f => f.Field == "Reason" && f.After == "Two cups were broken."));
        // The change is stored before the agent's step observer is told it was proposed: wait for that line (the promise), not for a time.
        var demoFeed = _app.Services.GetRequiredService<DemoFeed>();
        for (var i = 0; i < 300 && !demoFeed.Snapshot().Any(f => f.Lane == "agent" && f.ChangeSetId == cs.Id); i++) await Task.Delay(50);
        Assert.Contains(demoFeed.Snapshot(), f => f.Lane == "agent" && f.ChangeSetId == cs.Id);
        using var check = _app.Services.CreateScope();
        Assert.Equal(0m, check.ServiceProvider.GetRequiredService<OpsContext>().Orders.Single(o => o.Id == 10249).RefundedOnOrder); // nothing applied
    }

    [Fact]
    public async Task A_complaint_about_a_missing_order_is_refused_and_starts_nothing()
    {
        using var scope = _app.Services.CreateScope();
        await Assert.ThrowsAsync<BusinessRuleException>(() => scope.ServiceProvider.GetRequiredService<ComplaintService>().File(1, 30m, "x", default));
        await Task.Delay(1500);
        Assert.Empty(await _app.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 10, default));
    }
}
