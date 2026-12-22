using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// <see cref="VetoableExecutionContext.Mode"/> is public API for the app's own actions (docs/reference/execution-context.md,
/// docs/recipes/side-effects.md). What those pages say about it is pinned here: which run sees which mode, that the action runs
/// before the commit at apply, and the written limit that a write through another connection is not part of the dry run's rollback.
/// </summary>
public class ExecutionModeTests
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");

    /// <summary>An action of the app that asks which run it is in, as the docs show.</summary>
    public sealed class ModeProbe(ShopDb db, VetoableExecutionContext run)
    {
        /// <summary>The mode each call saw, by the tag its test gave it.</summary>
        public static readonly ConcurrentDictionary<string, ConcurrentQueue<ExecutionMode>> Seen = new();

        /// <summary>The mode the constructor saw: the context is set before the action's class is made.</summary>
        private readonly ExecutionMode _atConstruction = run.Mode;

        [AgentAction("probe.hold", Description = "Put an order on hold")]
        public async Task Hold(int orderId, string tag, CancellationToken ct = default)
        {
            Assert.Equal(_atConstruction, run.Mode);
            Seen.GetOrAdd(tag, _ => new()).Enqueue(run.Mode);
            var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
            order.Status = "Held";
            await db.SaveChangesAsync(ct);
        }

        /// <summary>Queues a job in a store of its own, through its own connection; <paramref name="skipInDryRun"/> is the docs' last resort.</summary>
        [AgentAction("probe.job", Description = "Put an order on hold and queue a job in another database")]
        public async Task HoldWithJob(int orderId, string jobs, bool skipInDryRun, CancellationToken ct = default)
        {
            var order = await db.Orders.SingleAsync(o => o.Id == orderId, ct);
            order.Status = "Held";
            await db.SaveChangesAsync(ct);
            if (skipInDryRun && run.Mode == ExecutionMode.DryRun) return;
            await using var other = new SqliteConnection(jobs);
            await other.OpenAsync(ct);
            await using var insert = other.CreateCommand();
            insert.CommandText = "INSERT INTO Jobs (Mode) VALUES ($mode)";
            insert.Parameters.AddWithValue("$mode", run.Mode.ToString());
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    private static Shop Make() => new(extra: s => s.AddScoped<ModeProbe>(), configureVetoable: v => v.AddActions<ModeProbe>());

    private static ExecutionMode[] SeenBy(string tag) => ModeProbe.Seen.TryGetValue(tag, out var modes) ? [.. modes] : [];

    [Fact]
    public async Task Mode_is_DryRun_for_a_suggestion_and_a_preview_Apply_at_apply_and_Normal_when_the_apps_own_code_calls_the_method()
    {
        await using var shop = Make();
        var tag = Guid.NewGuid().ToString("N");

        // A preview is a dry run that stores nothing.
        await shop.Vetoable.PreviewAsync(shop.Actions.Call("probe.hold", new { orderId = 1048, tag }), Jordan);
        Assert.Equal([ExecutionMode.DryRun], SeenBy(tag));
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));

        // Making the suggestion is a dry run too: rolled back.
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("probe.hold", new { orderId = 1048, tag }), Jordan, InitiatorKind.Human);
        Assert.Equal([ExecutionMode.DryRun, ExecutionMode.DryRun], SeenBy(tag));
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));

        // The last approval applies: the method runs again, in Apply, and its rows are kept.
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal([ExecutionMode.DryRun, ExecutionMode.DryRun, ExecutionMode.Apply], SeenBy(tag));
        Assert.Equal("Held", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));

        // The app's own code (a page, a job) calls the same method outside Vetoable: Normal, and its own SaveChanges saves.
        using (var scope = shop.Services.CreateScope())
        {
            Assert.Equal(ExecutionMode.Normal, scope.ServiceProvider.GetRequiredService<VetoableExecutionContext>().Mode);
            await scope.ServiceProvider.GetRequiredService<ModeProbe>().Hold(1049, tag);
        }
        Assert.Equal(ExecutionMode.Normal, SeenBy(tag)[^1]);
        Assert.Equal("Held", shop.Query(db => db.Orders.Single(o => o.Id == 1049).Status));
    }

    /// <summary>
    /// The limit of "skip it in the rehearsal": at apply the method runs before Vetoable knows whether the result is kept. When the data
    /// moved meanwhile the suggestion ends out of date and its rows are rolled back, but the method did run in Apply mode.
    /// </summary>
    [Fact]
    public async Task At_apply_the_method_runs_before_the_commit_so_it_has_run_in_Apply_mode_even_when_the_suggestion_ends_out_of_date()
    {
        await using var shop = Make();
        var tag = Guid.NewGuid().ToString("N");
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("probe.hold", new { orderId = 1048, tag }), Jordan, InitiatorKind.Human);

        shop.Query(db => { db.Orders.Single(o => o.Id == 1048).Status = "Shipped"; return db.SaveChanges(); }); // the data moves while it waits

        Assert.Equal(ChangeSetStatus.Stale, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal("Shipped", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status)); // nothing was applied
        Assert.Equal([ExecutionMode.DryRun, ExecutionMode.Apply], SeenBy(tag));               // and yet the method ran at apply
    }

    /// <summary>
    /// The written limit (docs/limits.md): a job queued through a separate database connection is outside the dry run's transaction, so
    /// its rollback does not take the job back. With the mode check the dry run queues nothing and the apply queues one.
    /// </summary>
    [Theory]
    [InlineData(false, new[] { "DryRun", "Apply" })]
    [InlineData(true, new[] { "Apply" })]
    public async Task A_job_queued_through_another_connection_is_not_taken_back_with_the_dry_run(bool skipInDryRun, string[] queued)
    {
        var jobs = $"Data Source=file:jobs{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keep = new SqliteConnection(jobs);
        await keep.OpenAsync();
        await using (var create = keep.CreateCommand()) { create.CommandText = "CREATE TABLE Jobs (Mode TEXT NOT NULL)"; await create.ExecuteNonQueryAsync(); }
        async Task<string[]> Queued()
        {
            await using var read = keep.CreateCommand();
            read.CommandText = "SELECT Mode FROM Jobs ORDER BY rowid";
            var modes = new List<string>();
            await using var rows = await read.ExecuteReaderAsync();
            while (await rows.ReadAsync()) modes.Add(rows.GetString(0));
            return [.. modes];
        }

        await using var shop = Make();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("probe.job", new { orderId = 1048, jobs, skipInDryRun }), Jordan, InitiatorKind.Human);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status)); // the order's row was rolled back
        Assert.Equal(queued[..^1], await Queued());                                                // the job was not, unless the action skipped it

        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        Assert.Equal(queued, await Queued());
    }
}
