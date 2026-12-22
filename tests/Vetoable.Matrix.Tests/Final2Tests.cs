using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.Matrix.Tests;

public sealed class Final2Service(ShopDb db, IServiceProvider services)
{
    private DbConnection Other() => services.GetRequiredService<Func<DbConnection>>()();
    private async Task Touch(CancellationToken ct) { (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched"; await db.SaveChangesAsync(ct); }

    private static async Task Exec(DbConnection conn, DbTransaction? tx, string sql, CancellationToken ct = default)
    {
        await using var c = conn.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        await c.ExecuteNonQueryAsync(ct);
    }

    /// <summary>K1 (A14c, written limit): raw DbTransaction.Commit().</summary>
    [AgentAction("g2.raw_tx_commit")]
    public async Task RawTxCommit(CancellationToken ct)
    {
        await Touch(ct);
        await db.Database.CurrentTransaction!.GetDbTransaction().CommitAsync(ct);
    }

    /// <summary>K2: SQLite raw COMMIT + BEGIN on the run's own connection: the transaction object never notices.</summary>
    [AgentAction("g2.sqlite_commit_begin")]
    public async Task SqliteCommitBegin(CancellationToken ct)
    {
        await Touch(ct);
        var conn = db.Database.GetDbConnection();
        var tx = db.Database.CurrentTransaction!.GetDbTransaction();
        await Exec(conn, tx, "COMMIT", ct);
        await Exec(conn, tx, "BEGIN", ct);
    }

    /// <summary>K5: sync SaveChanges, then a sync raw write on another connection.</summary>
    [AgentAction("g2.sync_then_raw")]
    public Task SyncThenRaw(CancellationToken ct)
    {
        db.Orders.Single(o => o.Id == 1048).Status = "Touched";
        db.SaveChanges();
        using var conn = Other();
        conn.Open();
        using var c = conn.CreateCommand();
        c.CommandText = "UPDATE \"Orders\" SET \"Status\" = 'HackedSync' WHERE \"Id\" = 1049";
        c.ExecuteNonQuery();
        return Task.CompletedTask;
    }

    /// <summary>K6: an EF relational command built by hand with no context, on the run's own connection
    /// (what the HiLo allowance lets through: Context null + same connection + CommandSource.Unknown).</summary>
    [AgentAction("g2.contextless")]
    public async Task Contextless(CancellationToken ct)
    {
        await Touch(ct);
        var cmd = db.GetService<IRawSqlCommandBuilder>().Build("UPDATE \"TaxRates\" SET \"Region\" = 'CTXLESS' WHERE \"Id\" = 1");
        await cmd.ExecuteNonQueryAsync(new RelationalCommandParameterObject(
            db.GetService<IRelationalConnection>(), null, null, null, db.GetService<IRelationalCommandDiagnosticsLogger>()), ct);
    }

    /// <summary>K7: CloseConnection inside the action, then save.</summary>
    [AgentAction("g2.close_connection")]
    public async Task CloseConnection(CancellationToken ct)
    {
        await Touch(ct);
        await db.Database.CloseConnectionAsync();
        (await db.Orders.SingleAsync(o => o.Id == 1049, ct)).Status = "AfterClose";
        await db.SaveChangesAsync(ct);
    }

    /// <summary>M1: the same row through two instances (ChangeTracker.Clear): the merged item keeps the detached first instance.</summary>
    [AgentAction("g2.clear_and_move")]
    public async Task ClearAndMove(int orderId, string region, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Status = "Step1";
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Region = region;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>M2: a new row saved, then re-attached through another instance and changed.</summary>
    [AgentAction("g2.create_clear_edit")]
    public async Task CreateClearEdit(CancellationToken ct)
    {
        var r = new Refund { OrderId = 1048, Amount = 1m, Reason = "a" };
        db.Refunds.Add(r);
        await db.SaveChangesAsync(ct);
        var id = r.Id;
        db.ChangeTracker.Clear();
        (await db.Refunds.SingleAsync(x => x.Id == id, ct)).Reason = "b";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>K3: an app transaction interceptor (audit) writing on its own, already open connection when EF makes a savepoint.</summary>
public sealed class SavepointAuditor(Func<DbConnection> open) : DbTransactionInterceptor
{
    public bool Armed;
    public string Result = "not run";
    private DbConnection? _conn;
    public async Task PrepareAsync() { _conn = open(); await _conn.OpenAsync(); }

    public override async ValueTask<InterceptionResult> CreatingSavepointAsync(DbTransaction transaction, TransactionEventData eventData,
        InterceptionResult result, CancellationToken ct = default)
    {
        if (!Armed) return result;
        Armed = false;
        try
        {
            await using var c = _conn!.CreateCommand();
            c.CommandText = "INSERT INTO \"TaxRates\" (\"Id\", \"Region\", \"Rate\") VALUES (556, 'SAVEPOINT_AUDIT', 0)";
            await c.ExecuteNonQueryAsync(ct);
            Result = "written";
        }
        catch (Exception ex) { Result = ex.GetType().Name + ": " + ex.Message; throw; }
        return result;
    }
}

/// <summary>K4: an app command interceptor (audit) writing on its own, already open connection (no physical open to trace).</summary>
public sealed class PreopenedAuditor(Func<DbConnection> open) : DbCommandInterceptor
{
    public bool Armed;
    public string Result = "not run";
    private DbConnection? _conn;
    public async Task PrepareAsync() { _conn = open(); await _conn.OpenAsync(); }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData e,
        InterceptionResult<DbDataReader> r, CancellationToken ct = default)
    {
        if (!Armed) return r;
        Armed = false;
        try
        {
            await using var c = _conn!.CreateCommand();
            c.CommandText = "INSERT INTO \"TaxRates\" (\"Id\", \"Region\", \"Rate\") VALUES (557, 'CMD_AUDIT', 0)";
            await c.ExecuteNonQueryAsync(ct);
            Result = "written";
        }
        catch (Exception ex) { Result = ex.GetType().Name + ": " + ex.Message; throw; }
        return r;
    }
}

/// <summary>W1: an authorizer that throws for one approver (a user removed from the directory).</summary>
public sealed class ThrowingAuthorizer : IVetoableAuthorizer
{
    public bool Armed;
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) =>
        Armed && p.Id == "gone" ? throw new KeyNotFoundException("no such user in the directory") : Task.FromResult(true);
}

// ---- V1: an FK to an [AgentHidden] entity ----
public sealed class Visit2 { public int Id { get; set; } public int PatientId { get; set; } public string Note { get; set; } = ""; }
[AgentHidden] public sealed class Patient2 { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class ClinicDb(DbContextOptions<ClinicDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Patient2>();
        b.Entity<Visit2>().HasOne<Patient2>().WithMany().HasForeignKey(v => v.PatientId);
    }
}


/// <summary>Final review 2 (K2-K7, M1, V1, V2, W1) as regression tests: each asserts the guard holds.</summary>
[Collection("db")]
public class Final2Tests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private Shop Shop(Provider p, bool autoApply = true, Action<VetoableBuilder>? more = null, Action<IServiceCollection>? extra = null)
    {
        var use = dbs.Fresh(p);
        return new Shop(autoApply, useDatabase: use,
            extra: s => { s.AddSingleton(Databases.OtherConnection(use)); s.AddScoped<Final2Service>(); extra?.Invoke(s); },
            configureVetoable: v => { v.AddActions<Final2Service>(); more?.Invoke(v); });
    }

    private static string Status(Shop shop, int id) => shop.Query(db => db.Orders.Single(o => o.Id == id).Status);

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task K1_a_raw_DbTransaction_commit_fails_the_run_written_limit(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.raw_tx_commit", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count())); // detected: no ChangeSet; the write it committed is the written limit A14c
    }

    [Fact]
    public async Task K2_SQLite_raw_commit_is_turned_into_a_rollback_and_the_run_fails()
    {
        await using var shop = Shop(Provider.Sqlite);
        await Assert.ThrowsAnyAsync<VetoableException>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.sqlite_commit_begin", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal("Delivered", Status(shop, 1048));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task K3_a_savepoint_interceptor_on_its_own_connection_fails_the_run(Provider p)
    {
        var use = dbs.Fresh(p);
        var auditor = new SavepointAuditor(Databases.OtherConnection(use));
        await using var shop = new Shop(useDatabase: use, interceptor: auditor);
        await auditor.PrepareAsync();
        auditor.Armed = true;
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
        if (p == Provider.SqlServer) Assert.Equal(0, shop.Query(db => db.TaxRates.Count(t => t.Id == 556))); // refused before it ran
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task K4_a_command_interceptor_with_an_open_connection_fails_the_run(Provider p)
    {
        var use = dbs.Fresh(p);
        var auditor = new PreopenedAuditor(Databases.OtherConnection(use));
        await using var shop = new Shop(useDatabase: use, interceptor: auditor);
        await shop.Services.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 1, default); // Vetoable's tables are in place before (ADR 0011)
        await auditor.PrepareAsync();
        auditor.Armed = true;
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1049, note = "n" }), Jordan, InitiatorKind.Human));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
        if (p == Provider.SqlServer) Assert.Equal(0, shop.Query(db => db.TaxRates.Count(t => t.Id == 557)));
    }

    [Theory, InlineData(Provider.Postgres), InlineData(Provider.SqlServer)]
    public async Task K5_a_sync_save_does_not_leave_the_flow_open(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.sync_then_raw", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal("Delivered", Status(shop, 1049));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task K6_a_hand_built_context_less_command_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.contextless", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal("ON", shop.Query(db => db.TaxRates.Single(t => t.Id == 1).Region));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task K7_closing_the_connection_inside_the_action_writes_nothing(Provider p)
    {
        await using var shop = Shop(p);
        try { await shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.close_connection", new { }), Jordan, InitiatorKind.Human); } catch (Exception) { }
        Assert.Equal("Delivered", Status(shop, 1048));
        Assert.Equal("Delivered", Status(shop, 1049));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task M1_moving_a_row_out_of_scope_after_Clear_is_still_refused(Provider p)
    {
        await using var shop = Shop(p, more: v => v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true));
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("g2.clear_and_move", new { orderId = 1048, region = "QC" }), Jordan, InitiatorKind.Human));
        Assert.Equal("ON", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task V2_the_agent_never_reads_a_people_only_reason_E4(Provider p)
    {
        await using var shop = Shop(p, autoApply: false, more: v => v.AddAgentProfile("agent:del", ["orders.delete"]));
        var agent = Jordan.Via(Principal.Agent("agent:del"));
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.delete", new { orderId = 1049, loadRefunds = false }), agent, InitiatorKind.Agent);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1049, Amount = 1m, Reason = "later" }); return db.SaveChanges(); });
        var failed = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        var seen = await new AgentView(shop.Services.GetRequiredService<SemanticModel>(), shop.Vetoable.Permissions, agent).ChangeSetAsync(failed, default);
        Assert.Equal(ChangeSetStatus.Failed, failed.Status);
        Assert.Contains("would change related rows", failed.StatusReason); // people keep the detail
        Assert.Equal(AgentView.GenericError, seen.Reason);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task W1_one_ChangeSet_that_throws_never_blocks_the_sweeper(Provider p)
    {
        var clock = new MovableClock();
        var auth = new ThrowingAuthorizer();
        await using var shop = Shop(p, autoApply: false, extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(auth));
            s.AddVetoableBackground<ShopDb>(o => o.Batch = 10);
        });
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        async Task<ChangeSet> ApprovedWithApplyRequested(int order, Principal approver)
        {
            var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = order, note = "n" }), Jordan, InitiatorKind.Human);
            cs = await shop.Vetoable.ApproveAsync(cs.Id, approver);
            var marked = cs with { Version = cs.Version + 1, ApplyRequested = true };
            Assert.True(await store.TryUpdateAsync(marked, cs.Version, new AuditDraft(cs.Id, "ApplyRetryScheduled", "vetoable:system", clock.UtcNow, AuditPayload.Retry(0, "crashed")), [], default));
            return marked;
        }
        var first = await ApprovedWithApplyRequested(1048, Principal.Human("gone"));
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        var second = await ApprovedWithApplyRequested(1049, Priya);
        auth.Armed = true;
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();
        for (var i = 0; i < 8; i++) { await sweeper.SweepOnceAsync(default); clock.UtcNow = clock.UtcNow.AddMinutes(10); }
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(second.Id, default))!.Status);
        Assert.Equal(ChangeSetStatus.Failed, (await store.GetAsync(first.Id, default))!.Status); // gave up after N attempts
    }

    [Fact]
    public async Task V1_a_foreign_key_to_an_AgentHidden_entity_is_masked_and_not_filterable()
    {
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await using var db = new ClinicDb(new DbContextOptionsBuilder<ClinicDb>().UseSqlite(conn).Options);
        var model = SemanticModelBuilder.Build(db.Model, new ActionRegistry([]));
        var view = new AgentView(model, new PermissionGate(new AllowAll(), new AgentProfiles().Add("agent:x", [])), Jordan.Via(Principal.Agent("agent:x")));
        var rows = await view.RowsAsync("Visit2", [new Dictionary<string, object?> { ["Id"] = 1, ["PatientId"] = 42, ["Note"] = "n" }], default);
        Assert.Equal(IVetoableQuery.Masked, rows.Single()["PatientId"]);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => view.CheckQueryAsync(
            new QueryRequest("Visit2", [new QueryFilter("PatientId", "eq", System.Text.Json.JsonDocument.Parse("42").RootElement)]), default));
    }

    [Fact]
    public void C5_a_key_with_generated_and_non_generated_parts_is_refused_at_startup()
    {
        using var ctx = new TenantDb();
        var ex = Assert.Throws<InvalidOperationException>(() => ModelValidation.ThrowIfUnsupported(ctx.Model));
        Assert.Contains("generated and non-generated parts", ex.Message);
    }
}

public sealed class YTenantItem { public int TenantId { get; set; } public int Id { get; set; } public string Name { get; set; } = ""; }

public sealed class TenantDb : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlite("DataSource=:memory:");
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<YTenantItem>().HasKey(x => new { x.TenantId, x.Id });
        b.Entity<YTenantItem>().Property(x => x.Id).ValueGeneratedOnAdd();
    }
}
