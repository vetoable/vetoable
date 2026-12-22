using Microsoft.Extensions.Logging.Abstractions;
using NorthwindOps;
using Vetoable.Sandbox;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>A clock the tests move by hand (cell expiry).</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal static class CellTestKit
{
    public static CellFactory Factory(TimeProvider? clock = null, ILoggerFactory? loggers = null) =>
        new(loggers ?? NullLoggerFactory.Instance, clock ?? TimeProvider.System, new SandboxOptions { IdleDispatch = TimeSpan.FromSeconds(30) });

    /// <summary>Files a complaint the way the shop's own code does, and waits for the assistant's run to end.</summary>
    public static async Task<RunOutcome> ComplainAsync(Cell cell, int orderId, decimal asked, string text)
    {
        Task<RunOutcome> outcome;
        await using (var scope = cell.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
            var complaintId = await scope.ServiceProvider.GetRequiredService<ComplaintService>().File(orderId, asked, text, default);
            outcome = cell.Agent.Expect(Api.Complaints.TriggerRowId(db), complaintId, orderId, asked);
        }
        await cell.Pump.RunOnceAsync(default);
        return await outcome.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
