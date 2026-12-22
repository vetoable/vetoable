using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Delivers effects and events from the outbox (ADR 0005 §2): at least once, in order per ChangeSet (a later row of a ChangeSet
/// waits while an earlier one is pending), each row claimed with a lease so several instances can run. Failures retry with
/// backoff; after MaxAttempts the row is Poison and a "vetoable.effect.poisoned" event is written.
/// </summary>
public sealed class VetoableDispatcher<TContext>(IServiceScopeFactory scopes, IVetoableClock clock, VetoableBackgroundOptions options)
    : BackgroundService where TContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (VetoableUpgrade.ScriptRequested) return; // `upgrade --script` changes nothing: no delivery (ADR 0025 §6)
        await HostedLoop.RunAsync(DispatchUntilQuietAsync, options.Interval, stoppingToken);
    }

    /// <summary>
    /// One look of the background delivery: passes of <see cref="DispatchOnceAsync"/> one after another while a pass still delivers.
    /// A pass takes only the earliest waiting row of a suggestion (head of line, ADR 0005 §2), so one pass per look meant one row of
    /// a suggestion per interval: three effects took three intervals. The order is the pass's own and does not change: the next row of
    /// a suggestion is taken only after the one before it is done, and a row that failed still holds back the rows behind it until its
    /// next attempt is due. Ends with the first pass that delivers nothing, or after <see cref="PassesPerLook"/> passes.
    /// </summary>
    internal async Task<int> DispatchUntilQuietAsync(CancellationToken ct)
    {
        var total = 0;
        for (var pass = 0; pass < PassesPerLook && !ct.IsCancellationRequested; pass++)
        {
            var delivered = await DispatchOnceAsync(ct);
            if (delivered == 0) break;
            total += delivered;
        }
        return total;
    }

    /// <summary>A look never goes on for ever: a suggestion with more rows than this goes on at the next look.</summary>
    internal const int PassesPerLook = 64;

    /// <summary>One pass over what is due; returns how many rows were delivered. Of one suggestion it delivers at most one row: its earliest waiting one.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<TContext>();
        await VetoableTables.EnsureAsync(db, ct);
        var now = clock.UtcNow;
        // In SQL, before the limit (D1): only rows that are due and not claimed, and for a ChangeSet only its earliest
        // pending row (head-of-line by Position: the event of a version, then its effects - D5). App rows are independent.
        var outbox = db.Set<OutboxRow>();
        var eligible = await outbox.AsNoTracking()
            .Where(o => o.State == OutboxState.Pending
                        && (o.NextAttemptAtUtc == null || o.NextAttemptAtUtc <= now)
                        && (o.ClaimedUntilUtc == null || o.ClaimedUntilUtc < now))
            .Where(o => o.ChangeSetId == Guid.Empty
                        || !outbox.Any(e => e.ChangeSetId == o.ChangeSetId && e.State == OutboxState.Pending && e.Position < o.Position))
            .OrderBy(o => o.Position).ThenBy(o => o.Id)
            .Take(options.Batch).ToListAsync(ct);

        var delivered = 0;
        foreach (var row in eligible)
        {
            var until = now + options.Lease;
            var claimed = await db.Set<OutboxRow>()
                .Where(o => o.Id == row.Id && o.State == OutboxState.Pending && (o.ClaimedUntilUtc == null || o.ClaimedUntilUtc < now))
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.ClaimedUntilUtc, until), ct);
            if (claimed != 1) continue; // another instance has it

            try
            {
                var message = row.Kind == OutboxRow.EventKind || row.ChangeSetId == Guid.Empty
                    ? new OutboxMessage(row.Id, row.ChangeSetId, row.Kind, row.Description, row.PayloadJson)
                    : await EffectFieldValues.FillAsync(sp, new OutboxMessage(row.Id, row.ChangeSetId, row.Kind, row.Description, row.PayloadJson), ct);
                if (row.Kind == OutboxRow.EventKind)
                    foreach (var h in sp.GetServices<IVetoableEventHandler>()) await h.HandleAsync(message, ct);
                else
                    await (sp.GetServices<IVetoableEffectHandler>().FirstOrDefault(h => h.Kind == row.Kind)
                           ?? throw new InvalidOperationException($"No handler for effects of kind '{row.Kind}'.")).HandleAsync(message, ct);

                await db.Set<OutboxRow>().Where(o => o.Id == row.Id && o.ClaimedUntilUtc == until).ExecuteUpdateAsync(s => s // still our lease (D4)
                    .SetProperty(o => o.State, OutboxState.Done).SetProperty(o => o.DispatchedAtUtc, clock.UtcNow)
                    .SetProperty(o => o.ClaimedUntilUtc, (DateTimeOffset?)null), ct);
                delivered++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var attempts = row.Attempts + 1;
                var poison = attempts >= options.MaxAttempts;
                var next = clock.UtcNow + TimeSpan.FromSeconds(Math.Min(3600, Math.Pow(2, attempts)));
                var updated = await db.Set<OutboxRow>().Where(o => o.Id == row.Id && o.ClaimedUntilUtc == until).ExecuteUpdateAsync(s => s // D4
                    .SetProperty(o => o.Attempts, attempts)
                    .SetProperty(o => o.State, poison ? OutboxState.Poison : OutboxState.Pending)
                    .SetProperty(o => o.NextAttemptAtUtc, poison ? null : next)
                    .SetProperty(o => o.LastError, ex.GetType().Name)
                    .SetProperty(o => o.ClaimedUntilUtc, (DateTimeOffset?)null), ct);
                if (poison && updated == 1 && row.Kind != OutboxRow.EventKind) // an event that cannot be delivered is not re-announced as an event (D3)
                {
                    db.Set<OutboxRow>().Add(new OutboxRow
                    {
                        Id = $"{row.Id}:poisoned", ChangeSetId = Guid.Empty, Kind = OutboxRow.EventKind, Description = "vetoable.effect.poisoned",
                        PayloadJson = System.Text.Json.JsonSerializer.Serialize(new { specversion = "1.0", id = $"{row.Id}:poisoned", source = ChangeSetEvent.Source,
                            type = "vetoable.effect.poisoned", subject = row.ChangeSetId.ToString(), data = new { outbox = row.Id, kind = row.Kind, error = ex.GetType().Name } }),
                    });
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        return delivered;
    }
}

/// <summary>
/// Moves ChangeSets that would otherwise wait forever (ADR 0005 §3): past TTL → Expired; Approved, apply requested (or
/// auto-apply) and due → applied by vetoable:system, retried with backoff on transient failures. A ChangeSet waiting for a
/// person to press apply is left alone.
/// </summary>
public sealed class VetoableSweeper(ChangeSetService vetoable, IChangeSetStore store, IVetoableClock clock, VetoableBackgroundOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (VetoableUpgrade.ScriptRequested) return; // `upgrade --script` changes nothing: nothing expired or applied (ADR 0025 §6)
        await HostedLoop.RunAsync(SweepOnceAsync, options.Interval, stoppingToken);
    }

    /// <summary>Suggestions a newer version wrote (ADR 0029 §9), by the version they had: this process leaves them alone from then on.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, long> _leftAlone = new();

    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var moved = 0;
        foreach (var cs in await store.ListDueAsync(clock.UtcNow, options.Batch, ct)) // only what is due, oldest deadline first (D2)
        {
            try
            {
                if (clock.UtcNow >= cs.ExpiresAtUtc) { await vetoable.ExpireAsync(cs.Id, ct); moved++; }
                else if (_leftAlone.TryGetValue(cs.Id, out var seen) && seen == cs.Version) { } // a newer version's: not read and verified again every round
                else if (cs is { Status: ChangeSetStatus.Approved, ApplyRequested: true } && (cs.NextAttemptAtUtc is null || cs.NextAttemptAtUtc <= clock.UtcNow))
                {
                    // Not moved: another runner (a request, another instance) is applying it and this one ran nothing (ADR 0032).
                    if ((await vetoable.ApplyUnlessHeldAsync(cs.Id, ct)).Version != cs.Version) moved++;
                }
            }
            catch (VetoableTransientException) { moved++; } // recorded as an attempt; due again later
            catch (WrittenByNewerVersionException) { _leftAlone[cs.Id] = cs.Version; } // left exactly as it is; looked at again only if its version moves, or after a restart
            catch (ConcurrencyConflictException) { }        // someone else moved it
            catch (InvalidTransitionException) { }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Anything else is this ChangeSet's problem, never the whole batch's (W1): one more attempt, Failed after N.
                // Not while another runner is applying it: the write would end that runner's claim (ADR 0032). Then nothing is written.
                try { if ((await vetoable.RecordFailedAttemptAsync(cs.Id, ex, ct)).Version != cs.Version) moved++; } catch (VetoableException) { }
            }
        }
        return moved;
    }
}

public static class VetoableBackgroundExtensions
{
    /// <summary>The dispatcher and the sweeper as hosted services (safe on several instances).</summary>
    public static IServiceCollection AddVetoableBackground<TContext>(this IServiceCollection services, Action<VetoableBackgroundOptions>? configure = null)
        where TContext : DbContext
    {
        var options = new VetoableBackgroundOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<VetoableDispatcher<TContext>>();
        services.AddSingleton(sp =>
        {
            ApplyClaimsCheck.Warn(sp.GetRequiredService<IChangeSetStore>(), sp.GetService<VetoableHealth>(), sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>());
            return ActivatorUtilities.CreateInstance<VetoableSweeper>(sp);
        });
        services.AddHostedService(sp => sp.GetRequiredService<VetoableDispatcher<TContext>>());
        services.AddHostedService(sp => sp.GetRequiredService<VetoableSweeper>());
        return services;
    }
}

/// <summary>
/// Background applying with a store that keeps no apply claims (ADR 0032): said at startup, in the log and on /health, because
/// nothing else would show it. The usual cause is a store that wraps the built-in one and does not pass IApplyClaims through.
/// </summary>
internal static class ApplyClaimsCheck
{
    public static string? Problem(IChangeSetStore store) => store is IApplyClaims ? null
        : $"The change set store ({store.GetType().Name}) does not implement IApplyClaims, so two applies of one suggestion can run at once: " +
          "its rows are still applied once, but the action's method can run twice, and with it anything the method does directly. " +
          "A store that wraps another one must pass IApplyClaims through (docs/extending.md).";

    public static void Warn(IChangeSetStore store, VetoableHealth? health, Microsoft.Extensions.Logging.ILoggerFactory? log = null)
    {
        if (Problem(store) is not { } problem) return;
        if (health is not null) health.WarnOnce("apply-claims", problem);
        else if (log is not null) Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log.CreateLogger("Vetoable"), "{Problem}", problem); // no health service to carry it: the log at least
    }
}

/// <summary>
/// The loop of both hosted services. Only the host's stop ends it: any exception of a round, a TaskCanceledException from an
/// HttpClient timeout included, is a failed round and the next one follows (final review 3, W2, D6).
/// </summary>
internal static class HostedLoop
{
    public static async Task RunAsync(Func<CancellationToken, Task> once, TimeSpan interval, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await once(stop); }
            catch (Exception) when (!stop.IsCancellationRequested) { /* next round */ }
            catch (Exception) { break; } // the host is stopping: whatever the round threw, end quietly (final review 4)
            await Task.Delay(interval, stop).ContinueWith(_ => { });
        }
    }
}
