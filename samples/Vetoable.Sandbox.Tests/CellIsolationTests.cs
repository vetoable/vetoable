using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.EntityFrameworkCore;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Tests;

/// <summary>
/// The cell spike (design task 1): AddVetoable works in a child provider per visitor, and two cells never see each other's
/// data, audit log, outbox or feed.
/// </summary>
public sealed class CellIsolationTests
{
    [Fact]
    public async Task A_complaint_in_cell_A_proposes_a_change_in_A_only()
    {
        var factory = CellTestKit.Factory();
        await using var a = await factory.CreateAsync();
        await using var b = await factory.CreateAsync();

        var outcome = await CellTestKit.ComplainAsync(a, 10249, 49.90m, "The vase arrived broken. I want my money back.");
        Assert.NotNull(outcome.ChangeSetId);

        var storeA = a.Services.GetRequiredService<IChangeSetStore>();
        var storeB = b.Services.GetRequiredService<IChangeSetStore>();
        var pending = Assert.Single(await storeA.ListAsync([ChangeSetStatus.Pending], 10, default));
        Assert.Equal(outcome.ChangeSetId, pending.Id);
        Assert.Equal("priya via agent:assistant", pending.Author.AuditId);
        Assert.Empty(await storeB.ListAsync(Enum.GetValues<ChangeSetStatus>(), 10, default));
        Assert.NotEmpty(await storeA.GetAuditAsync(default));
        Assert.Empty(await storeB.GetAuditAsync(default));
        Assert.Null(await storeB.GetAsync(pending.Id, default));

        Assert.NotEmpty(await Rows<OutboxRow>(a));
        Assert.Empty(await Rows<OutboxRow>(b));
        Assert.Single(await Rows<Complaint>(a));
        Assert.Empty(await Rows<Complaint>(b));
        Assert.Contains(a.Feed.Snapshot(), f => f.Lane == "agent" && f.ChangeSetId == pending.Id);
        Assert.Empty(b.Feed.Snapshot());
        Assert.Equal(0m, (await Rows<OrderLine>(a)).Where(l => l.OrderId == 10249).Sum(l => l.Refunded) + (await Rows<Order>(a)).Single(o => o.Id == 10249).RefundedOnOrder); // proposed only
    }

    [Fact]
    public async Task Merging_a_repeat_and_the_per_agent_window_see_only_the_visitors_own_cell()
    {
        // Every cell has a "priya" and the same assistant: a pending change in A is no twin for B, and A's count is not B's.
        var factory = CellTestKit.Factory();
        await using var a = await factory.CreateAsync();
        await using var b = await factory.CreateAsync();
        var outcome = await CellTestKit.ComplainAsync(a, 10249, 49.90m, "The vase arrived broken. I want my money back.");
        var pending = (await a.Services.GetRequiredService<IChangeSetStore>().GetAsync(outcome.ChangeSetId!.Value, default))!;
        var args = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(pending.Action.ArgumentsJson)!;
        var tool = Vetoable.Mcp.VetoableToolset.ToolName(pending.Action.ActionName);
        var inA = a.Services.GetRequiredService<Vetoable.Agent.AgentProposals>();
        var inB = b.Services.GetRequiredService<Vetoable.Agent.AgentProposals>();
        Assert.NotSame(inA, inB);

        Assert.Equal(pending.Id, await inA.SameAsync(pending.Author, tool, args, [pending.Id], TimeSpan.FromMinutes(10), default));
        Assert.Null(await inB.SameAsync(pending.Author, tool, args, [pending.Id], TimeSpan.FromMinutes(10), default));

        var one = new Vetoable.Agent.AgentLimits { MaxProposalsPerAgent = 1 };
        inA.Counted(pending.Author);
        Assert.NotNull(inA.Refusal(pending.Author, one, 0, tool));
        Assert.Null(inB.Refusal(pending.Author, one, 0, tool));
    }

    [Fact]
    public async Task A_lively_visitor_is_held_by_the_sandboxs_own_limits_not_the_agents_hourly_default()
    {
        // The sandbox allows 20 complaints per 10 minutes per cell; the agent's default (20 proposals an hour) must not
        // refuse the 21st first (PR #92 review): the cell sets the agent's limits from the sandbox's own.
        await using var cell = await CellTestKit.Factory().CreateAsync();
        var made = new List<Guid?>();
        for (var i = 1; i <= 21; i++)
            made.Add((await CellTestKit.ComplainAsync(cell, 10249, i / 100m, $"Item {i} arrived broken. I want my money back.")).ChangeSetId);
        Assert.All(made, id => Assert.NotNull(id));
        Assert.Equal(21, made.Distinct().Count());
        var limits = cell.Services.GetRequiredService<Vetoable.Agent.AgentChatOptions>().Limits;
        Assert.True(limits.MaxProposalsPerAgent >= new SandboxLimits().ComplaintsPer10MinutesPerCell * 6);
    }

    [Fact]
    public async Task Disposing_a_cell_drops_its_database()
    {
        var cell = await CellTestKit.Factory().CreateAsync();
        var connection = cell.ConnectionString;
        Assert.NotEmpty(await Rows<Order>(cell));
        await cell.DisposeAsync();

        await using var probe = new SqliteConnection(connection);
        await probe.OpenAsync();
        await using var cmd = probe.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'";
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Many_cells_share_one_EF_internal_provider()
    {
        var log = new CapturingLoggers();
        var factory = CellTestKit.Factory(loggers: log);
        var cells = new List<Cell>();
        for (var i = 0; i < 25; i++) cells.Add(await factory.CreateAsync());
        foreach (var c in cells) await c.DisposeAsync();
        Assert.DoesNotContain(log.Messages, m => m.Contains("ManyServiceProvidersCreatedWarning") || m.Contains("More than twenty"));
    }

    private static async Task<List<T>> Rows<T>(Cell cell) where T : class
    {
        await using var scope = cell.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OpsContext>().Set<T>().AsNoTracking().ToListAsync();
    }
}

/// <summary>Collects every log message (to prove a warning never happens).</summary>
internal sealed class CapturingLoggers : ILoggerFactory, ILoggerProvider, ILogger
{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Messages = new();
    public ILogger CreateLogger(string categoryName) => this;
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Messages.Enqueue($"{eventId.Name} {formatter(state, exception)}");
}
