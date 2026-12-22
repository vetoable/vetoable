using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vetoable.EntityFrameworkCore.Tests.Frozen;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0025 §9: a database of an OLD schema version with real rows, and the means to start the current library on it. The rows are
/// the ones the library really wrote at schema 6, with the version 1 fingerprints and audit hashes (<see cref="FrozenRows"/>, ADR 0029
/// §10: applied, rejected, pending, an agent's and a person's own suggestions, a question); the tables are then rewritten to the
/// frozen shape of <c>from</c> (<see cref="FrozenSchemas"/>), so neither the old database's shape nor its rows are made by the current library.
/// </summary>
public sealed class UpgradeRig : IAsyncDisposable
{
    public static readonly Principal Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus"), Jordan = Principal.Human("jordan");
    public static readonly (DateTimeOffset From, DateTimeOffset To) Window = (FrozenRows.WrittenAt.AddDays(-1), FrozenRows.WrittenAt.AddDays(1));

    private readonly Shop _seeded;
    private readonly Action<DbContextOptionsBuilder> _use;

    /// <summary>Change set id → (agent, action) as the library wrote them before the tables were made old.</summary>
    public Dictionary<Guid, (string? Agent, string Action)> Expected { get; } = new();
    public Guid Applied, Rejected, PendingAgentAlone, PendingDelegated, PendingOwn;
    public IReadOnlyList<AuditEntry> AuditBefore = [];
    public IReadOnlyList<SuggestionCount> CountsBefore = [];
    public IReadOnlyList<string> ReviewBefore = [];

    private UpgradeRig(Shop seeded, Action<DbContextOptionsBuilder> use) => (_seeded, _use) = (seeded, use);

    public static async Task<UpgradeRig> BuildAsync(int from, Action<DbContextOptionsBuilder> use)
    {
        var rig = new UpgradeRig(new Shop(useDatabase: use, extra: s => s.AddSingleton<IVetoableClock>(new FrozenClock())), use);
        await rig.SeedAsync();
        await FrozenSchemas.ReplaceTablesAsync(from, use);
        return rig;
    }

    /// <summary>
    /// The frozen rows (ADR 0029 §10) go into the current tables, and the shop's own data is put as the applied suggestion left it;
    /// what the library says about them now is kept, to be compared after the upgrade.
    /// </summary>
    private async Task SeedAsync()
    {
        var shop = _seeded;
        var rows = FrozenRows.Read();
        using (var scope = shop.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            await VetoableTables.EnsureAsync(db);
            await rows.WriteAsync(db);
            var held = await db.Orders.SingleAsync(o => o.Id == 1048); // what the applied orders.hold wrote
            (held.Status, held.InternalNote) = ("OnHold", "check the address");
            await db.SaveChangesAsync();
        }
        Guid One(Func<ChangeSetRow, bool> which) => rows.ChangeSets.Single(which).Id;
        Applied = One(r => r.Status == "Applied");
        Rejected = One(r => r.Status == "Rejected");
        PendingAgentAlone = One(r => r.Status == "Pending" && r.AuthorKind == "Agent");
        PendingDelegated = One(r => r.Status == "Pending" && r.AuthorId == "nora");
        PendingOwn = One(r => r.Status == "Pending" && r.AuthorId == "jordan");
        foreach (var r in rows.ChangeSets) Expected[r.Id] = (r.AgentId, r.ActionName);

        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(Applied, default))!.Status);
        Assert.Equal(ChangeSetStatus.Pending, (await store.GetAsync(PendingAgentAlone, default))!.Status);
        AuditBefore = await store.GetAuditAsync(default);
        Assert.All(AuditBefore, e => Assert.Equal(1, e.HashVersion)); // written by the version 1 rule, every one
        Assert.All(await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 100, default), cs => Assert.Equal(1, DiffFingerprint.VersionOf(cs.Fingerprint)));
        CountsBefore = Sorted(await store.CountSuggestionsAsync(new SuggestionCountQuery(Window.From, Window.To), default));
        ReviewBefore = await ReviewAsync(store);
        Assert.NotEmpty(CountsBefore);
        await AssertChainsAsync(store);
    }

    /// <summary>The review record's counts, one line per agent and action (the rows hold lists, which do not compare).</summary>
    private static async Task<IReadOnlyList<string>> ReviewAsync(IChangeSetStore store) =>
        (await ReviewRecord.ReadAsync(store, new ReviewRecordQuery(Window.From, Window.To), default))
        .Select(r => $"{r.Agent} {r.Action} suggested={r.Suggested} applied={r.Applied} rejected={r.Rejected} waiting={r.Waiting} redone={r.Redone} decided={r.Decided} reasons={r.Rejections.Count}").ToList();

    public static IReadOnlyList<SuggestionCount> Sorted(IEnumerable<SuggestionCount> counts) =>
        counts.OrderBy(c => c.AgentId, StringComparer.Ordinal).ThenBy(c => c.ActionName, StringComparer.Ordinal).ThenBy(c => c.Status).ToList();

    /// <summary>A new app on the same database (a restarted process; the caller disposes it): <c>seed: false</c>, so nothing but the library touches it.</summary>
    /// <remarks>Its clock stands an hour after the frozen rows were written (<see cref="FrozenClock"/>), so a waiting suggestion can still be decided.</remarks>
    public Shop Start(Action<VetoableBuilder>? configure = null, Action<IServiceCollection>? extra = null) =>
        new(useDatabase: _use, seed: false, configureVetoable: configure, extra: s => { s.AddSingleton<IVetoableClock>(new FrozenClock()); extra?.Invoke(s); });

    /// <summary>What the app's startup does: the schema check, as the host would start it.</summary>
    public static Task StartAsync(Shop app) =>
        app.Services.GetServices<IHostedService>().Single(h => h.GetType().Name.StartsWith("VetoableSchemaCheck")).StartAsync(default);

    public static IEnumerable<string> Notes(Shop app) => app.Services.GetRequiredService<VetoableHealth>().Notes;

    public static int Stamp(Shop app) => app.Query(db => db.Set<VetoableSchemaRow>().Single(r => r.Id == 1).Version);

    public static void SetStamp(Shop app, int version) => app.Query(db => db.Set<VetoableSchemaRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, version)));

    /// <summary>Every change set's chain verifies, and each chain has as many entries as its change set has versions.</summary>
    public static async Task AssertChainsAsync(IChangeSetStore store)
    {
        var all = await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 100, default);
        Assert.NotEmpty(all);
        foreach (var cs in all)
        {
            var result = AuditVerifier.Verify(cs, await store.GetAuditAsync(cs.Id, default));
            Assert.True(result.Intact, $"The chain of {cs.Id} does not verify: {string.Join("; ", result.Problems.Select(p => p.Text))}");
        }
    }

    /// <summary>What every upgrade must leave, whatever version it came from; the version's own columns are checked by <see cref="AssertFilled"/>.</summary>
    public async Task AssertUpgradedAsync(Shop app)
    {
        Assert.Equal(VetoableSchemaRow.Current, Stamp(app));
        var store = app.Services.GetRequiredService<IChangeSetStore>();
        Assert.Equal(AuditBefore, await store.GetAuditAsync(default)); // not one hashed field moved
        await AssertChainsAsync(store);
        Assert.Equal(CountsBefore, Sorted(await store.CountSuggestionsAsync(new SuggestionCountQuery(Window.From, Window.To), default)));
        Assert.Equal(ReviewBefore, await ReviewAsync(store));
        Assert.Single(await app.Services.GetRequiredService<IQuestionStore>().ListAsync(PendingOwn, 0, 10, default));
        AssertFilled(app);

        // A pending suggestion is still a live one: two approvals, and it applies.
        await app.Vetoable.ApproveAsync(PendingDelegated, Priya);
        var done = await app.Vetoable.ApproveAsync(PendingDelegated, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, done.Status);
        Assert.Equal(5m, app.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded));
        await AssertChainsAsync(store);
        // ADR 0029 §1, §10: that suggestion keeps its version 1 fingerprint, and its chain is now mixed (1, then 2) and verifies.
        Assert.Equal(1, DiffFingerprint.VersionOf(done.Fingerprint));
        Assert.Equal([1, 2, 2, 2], (await store.GetAuditAsync(PendingDelegated, default)).Select(e => e.HashVersion));
        Assert.All(done.Approvals, a => Assert.Equal(done.Fingerprint, a.Fingerprint));
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
        Assert.True(app.Query(db => HasColumn(db, "Audit", "HashVersion")));
        // 6 to 7 also counted a head for every chain that was there, and the heads moved on with the entries written since.
        var heads = app.Query(db => db.Set<AuditHeadRow>().AsNoTracking().ToList());
        var log = await store.GetAuditAsync(default);
        Assert.Equal(log.GroupBy(e => e.ChangeSetId).Select(g => (g.Key, (long)g.Count(), g.Max(e => e.Seq))).OrderBy(x => x.Key),
            heads.Select(h => (h.ChainId, h.Entries, h.LastSeq)).OrderBy(x => x.ChainId));
        foreach (var cs in await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 100, default))
            Assert.True((await AuditVerifier.VerifyAsync(store, cs, default)).Intact);
    }

    /// <summary>What the steps from this version added are there and filled (4 to 5: AgentId, ActionName and their two indexes; 5 to 6: IsTrial and Packages).</summary>
    public void AssertFilled(Shop app)
    {
        var rows = app.Query(db => db.Set<ChangeSetRow>().AsNoTracking().ToList());
        Assert.Equal(Expected.Count, rows.Count);
        foreach (var row in rows)
        {
            Assert.Equal(Expected[row.Id], (row.AgentId, row.ActionName));
            Assert.Equal(EfChangeSetStore<ShopDb>.FromRow(row).Author.ActingAgent?.Id, row.AgentId); // what the library itself writes at insert
        }
        foreach (var index in new[] { "IX_ChangeSets_ActionName_CreatedAtTicks", "IX_ChangeSets_AgentId_CreatedAtTicks" })
            Assert.True(app.Query(db => HasIndex(db, index)), $"index {index} is missing");
        Assert.True(app.Query(db => HasColumn(db, "ChangeSets", "AgentId") && HasColumn(db, "ChangeSets", "ActionName")));
        // 5 to 6 (ADR 0026): the trial mark, false for every row that was there, and the Packages table, empty.
        Assert.True(app.Query(db => HasColumn(db, "ChangeSets", "IsTrial") && HasColumn(db, "Packages", "Version")));
        Assert.All(rows, r => Assert.False(r.IsTrial));
        Assert.Empty(app.Query(db => db.Set<PackageRow>().AsNoTracking().ToList()));
    }

    public static bool HasColumn(DbContext db, string table, string column) => db.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM pragma_table_info({0}) WHERE name = {1}", table, column).Single() > 0,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM information_schema.columns WHERE table_schema = 'vetoable' AND table_name = {0} AND column_name = {1}", table, column).Single() > 0,
        _ => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID({0}) AND name = {1}", "vetoable." + table, column).Single() > 0,
    };

    public static bool HasIndex(DbContext db, string name, string table) => db.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", name).Single() > 0,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_indexes WHERE schemaname = 'vetoable' AND indexname = {0}", name).Single() > 0,
        _ => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE name = {0} AND object_id = OBJECT_ID({1})", name, "vetoable." + table).Single() > 0,
    };

    public static bool HasIndex(DbContext db, string name) => db.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = {0}", name).Single() > 0,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => db.Database.SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_indexes WHERE schemaname = 'vetoable' AND indexname = {0}", name).Single() > 0,
        _ => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE name = {0} AND object_id = OBJECT_ID('vetoable.ChangeSets')", name).Single() > 0,
    };

    public ValueTask DisposeAsync() => _seeded.DisposeAsync();
}
