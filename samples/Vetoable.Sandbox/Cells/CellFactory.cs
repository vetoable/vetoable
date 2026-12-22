using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NorthwindOps;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Sandbox.Cells;

/// <summary>
/// Builds a cell: a fresh ServiceCollection with exactly the shop's registration (AddNorthwindOps, which says
/// AddVetoable&lt;OpsContext&gt;()), plus what makes it a sandbox: emails into the feed, ChangeSet events into the streams, and
/// a dispatcher that runs per cell. The host's logger factory is shared, so EF Core reuses one internal provider for all cells.
/// </summary>
public sealed class CellFactory(ILoggerFactory loggers, TimeProvider clock, SandboxOptions options)
{
    /// <summary>Who may approve in every cell. Priya is support: the assistant acts for Priya, so Priya may only withdraw.</summary>
    public static readonly string[] Approvers = ["nora", "marcus"];

    // The approvers may read the customer's email and name where an effect names them (outbox.Field): they need to see who
    // an email goes to. Priya (support, the author) and the agent may not (ADR 0016 §12). The approvers also audit: they read
    // and check the whole log (<vetoable-audit>). Priya reads her own changes and the assistant's runs for her.
    private static readonly IConfiguration CellConfiguration = new ConfigurationBuilder()
        .AddInMemoryCollection(Approvers.Select((a, i) => new KeyValuePair<string, string?>($"Vetoable:Approvers:{i}", a)))
        .AddInMemoryCollection(Approvers.Select((a, i) => new KeyValuePair<string, string?>($"Vetoable:SensitiveReaders:{i}", a)))
        .AddInMemoryCollection(Approvers.Select((a, i) => new KeyValuePair<string, string?>($"Vetoable:Auditors:{i}", a)))
        .Build();

    public async Task<Cell> CreateAsync(CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("N");
        // A named shared-cache database: every DbContext of the cell opens its own connection to the same data, which lives
        // while the cell keeps one connection open (Reset and expiry leave nothing on disk).
        var keepAlive = new SqliteConnection($"Data Source=cell-{id};Mode=Memory;Cache=Shared");
        await keepAlive.OpenAsync(ct);
        var parts = new CellParts(clock);

        var services = new ServiceCollection();
        services.AddSingleton(loggers);
        services.AddLogging();
        services.AddSingleton(CellConfiguration);
        services.AddSingleton(clock);
        // Registered before the shop's agent: the dispatcher calls event handlers in order, streams first.
        services.AddSingleton<IVetoableEventHandler>(sp => new CellChangeSetEvents(parts.Events, sp));
        services.AddSingleton<IVetoableEffectHandler>(new SandboxEmails(parts.Feed));
        services.AddNorthwindOps(o => o.UseSqlite(keepAlive.ConnectionString), parts.Agent.OnStep);
        // The sandbox holds a visitor with its own limits (complaints per 10 minutes, writes per minute): the agent's hourly
        // proposal count must not refuse first (ADR 0020 §3). Its other limits - per run, results, history - stay.
        var chat = (Vetoable.Agent.AgentChatOptions)services.Last(d => d.ServiceType == typeof(Vetoable.Agent.AgentChatOptions)).ImplementationInstance!;
        chat.Limits = chat.Limits with { MaxProposalsPerAgent = Math.Max(chat.Limits.MaxProposalsPerAgent, options.Limits.ComplaintsPer10MinutesPerCell * 6 * 2) };
        // The library's dispatcher and sweeper, driven by the cell's pump instead of hosted loops (nudged by requests).
        services.AddSingleton(new VetoableBackgroundOptions { Interval = options.IdleDispatch });
        services.AddSingleton<VetoableDispatcher<OpsContext>>();
        services.AddSingleton<VetoableSweeper>();
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });

        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
                await db.Database.EnsureCreatedAsync(ct);
                OpsContext.Seed(db);
                await parts.Orders.PublishChangesAsync(db, ct); // remembers the seed; no event
            }
            parts.Pump = new CellPump(provider.GetRequiredService<VetoableDispatcher<OpsContext>>(), provider.GetRequiredService<VetoableSweeper>(),
                async token =>
                {
                    // After every round: changed order rows and new history lines go to the streams.
                    await using var scope = provider.CreateAsyncScope();
                    await parts.Orders.PublishChangesAsync(scope.ServiceProvider.GetRequiredService<OpsContext>(), token);
                    parts.History.Publish(await Api.State.HistoryAsync(provider.GetRequiredService<IChangeSetStore>(), parts.Feed.Snapshot(), token));
                }, options.IdleDispatch);
            await parts.Pump.RunOnceAsync(ct); // Vetoable creates its tables on first use: before the shop's first complaint
            var hosted = provider.GetServices<IHostedService>().ToList();
            foreach (var h in hosted) await h.StartAsync(ct);
            var cell = new Cell(id, clock.GetUtcNow(), provider, keepAlive, parts, hosted);
            parts.Pump.Start();
            return cell;
        }
        catch
        {
            await provider.DisposeAsync();
            await keepAlive.DisposeAsync();
            throw;
        }
    }
}
