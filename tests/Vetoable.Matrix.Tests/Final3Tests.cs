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

public sealed class Final3Service(ShopDb db, IServiceProvider services)
{
    private async Task Touch(CancellationToken ct) { (await db.Orders.SingleAsync(o => o.Id == 1048, ct)).Status = "Touched"; await db.SaveChangesAsync(ct); }

    private static async Task Exec(DbConnection conn, DbTransaction? tx, string sql, CancellationToken ct = default)
    {
        await using var c = conn.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        await c.ExecuteNonQueryAsync(ct);
    }

    public static volatile bool TimeOut;

    /// <summary>W2: an app service behind HttpClient that times out during apply only.</summary>
    [AgentAction("h3.times_out_at_apply")]
    public async Task TimesOutAtApply(CancellationToken ct)
    {
        await Touch(ct);
        if (TimeOut) throw new TaskCanceledException("HttpClient.Timeout elapsed");
    }

    /// <summary>M1b: one instance, moved out of scope, saved, then ChangeTracker.Clear(): the after-image entry is Detached.</summary>
    [AgentAction("h3.move_then_clear")]
    public async Task MoveThenClear(int orderId, string region, CancellationToken ct)
    {
        (await db.Orders.SingleAsync(o => o.Id == orderId, ct)).Region = region;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>M1c: the same with Entry(o).State = Detached.</summary>
    [AgentAction("h3.move_then_detach")]
    public async Task MoveThenDetach(int orderId, string region, CancellationToken ct)
    {
        var o = await db.Orders.SingleAsync(x => x.Id == orderId, ct);
        o.Region = region;
        await db.SaveChangesAsync(ct);
        db.Entry(o).State = EntityState.Detached;
    }

    /// <summary>K6b: a context-less EF command whose text merely mentions a sequence read.</summary>
    [AgentAction("h3.contextless_sequence_text")]
    public async Task ContextlessSequenceText(CancellationToken ct)
    {
        await Touch(ct);
        var cmd = db.GetService<IRawSqlCommandBuilder>().Build("UPDATE \"TaxRates\" SET \"Region\" = 'CTXLESS' WHERE \"Id\" = 1 /* NEXT VALUE FOR nextval( */");
        await cmd.ExecuteNonQueryAsync(new RelationalCommandParameterObject(
            db.GetService<IRelationalConnection>(), null, null, null, db.GetService<IRelationalCommandDiagnosticsLogger>()), ct);
    }

    /// <summary>K2b: SQLite raw ROLLBACK + BEGIN on the run's connection: no commit happens, so the commit hook never fires.</summary>
    [AgentAction("h3.sqlite_rollback_begin")]
    public async Task SqliteRollbackBegin(CancellationToken ct)
    {
        await Touch(ct);
        var conn = db.Database.GetDbConnection();
        var tx = db.Database.CurrentTransaction!.GetDbTransaction();
        await Exec(conn, tx, "ROLLBACK", ct);
        await Exec(conn, tx, "BEGIN", ct);
    }

    /// <summary>T1: the app's Npgsql data source filters some commands out of tracing; a write on another connection.</summary>
    [AgentAction("h3.untraced_other_connection")]
    public async Task UntracedOtherConnection(CancellationToken ct)
    {
        await Touch(ct);
        await using var conn = services.GetRequiredService<Npgsql.NpgsqlDataSource>().CreateConnection();
        await conn.OpenAsync(ct);
        await Exec(conn, null, "UPDATE \"TaxRates\" SET \"Region\" = 'UNTRACED' WHERE \"Id\" = 1", ct);
    }
}

/// <summary>W2: a user directory behind HttpClient: its timeout is a TaskCanceledException (an OperationCanceledException).</summary>
public sealed class TimingOutAuthorizer : IVetoableAuthorizer
{
    public bool Armed;
    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanUseActionAsync(Principal p, string action, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) =>
        Armed && p.Id == "gone" ? throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.") : Task.FromResult(true);
}

/// <summary>D6: a webhook effect handler whose HttpClient times out.</summary>
public sealed class TimingOutWebhook : IVetoableEffectHandler
{
    public string Kind => "webhook";
    public Task HandleAsync(OutboxMessage m, CancellationToken ct) => throw new TaskCanceledException("HttpClient.Timeout elapsed");
}


/// <summary>T2: an app transaction interceptor writing on the run's OWN connection and transaction when EF makes a savepoint
/// (the TransactionOp wildcard lets any command on the run's connection through while EF does transaction work).</summary>
public sealed class SameConnectionWriter(bool atSavepoint, bool atCommit) : DbTransactionInterceptor
{
    public int Writes;
    private static bool InRunContext(TransactionEventData e) => e.Context is ShopDb db && db.ChangeTracker.Entries<Order>().Any();

    private async Task Write(DbTransaction tx, CancellationToken ct)
    {
        await using var c = tx.Connection!.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "UPDATE \"TaxRates\" SET \"Rate\" = \"Rate\" + 1 WHERE \"Id\" = 1";
        await c.ExecuteNonQueryAsync(ct);
        Writes++;
    }

    public override async ValueTask<InterceptionResult> CreatingSavepointAsync(DbTransaction transaction, TransactionEventData e, InterceptionResult result, CancellationToken ct = default)
    {
        if (atSavepoint && InRunContext(e)) await Write(transaction, ct);
        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData e, InterceptionResult result, CancellationToken ct = default)
    {
        if (atCommit && InRunContext(e)) await Write(transaction, ct);
        return result;
    }
}

public sealed class ZTenant { public int Id { get; set; } public string Name { get; set; } = ""; }
public sealed class ZTenantItem { public int TenantId { get; set; } public int Id { get; set; } public string Name { get; set; } = ""; }

public sealed class TenantFkDb : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlite("DataSource=:memory:");
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ZTenantItem>().HasKey(x => new { x.TenantId, x.Id });
        b.Entity<ZTenantItem>().Property(x => x.Id).ValueGeneratedOnAdd();
        b.Entity<ZTenantItem>().HasOne<ZTenant>().WithMany().HasForeignKey(x => x.TenantId);
    }
}

/// <summary>Final review 3 (M1b, M1c, W2, D6, C5b) as regression tests: each asserts the guard holds.</summary>
[Collection("db")]
public class Final3Tests(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private Shop Shop(Provider p, bool autoApply = true, Action<VetoableBuilder>? more = null, Action<IServiceCollection>? extra = null)
    {
        var use = dbs.Fresh(p);
        return new Shop(autoApply, useDatabase: use,
            extra: s => { s.AddSingleton(Databases.OtherConnection(use)); s.AddScoped<Final3Service>(); extra?.Invoke(s); },
            configureVetoable: v => { v.AddActions<Final3Service>(); more?.Invoke(v); });
    }

    private static Action<VetoableBuilder> JordanOnlyOntario => v => v.AddRowScope<Order>(who => who.Id == "jordan" ? o => o.Region == "ON" : o => true);

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task M1b_save_then_Clear_cannot_move_a_row_out_of_scope(Provider p) => await Moved(p, "h3.move_then_clear");

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task M1c_save_then_Detach_cannot_move_a_row_out_of_scope(Provider p) => await Moved(p, "h3.move_then_detach");

    private async Task Moved(Provider p, string action)
    {
        await using var shop = Shop(p, more: JordanOnlyOntario);
        await Assert.ThrowsAnyAsync<VetoableException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call(action, new { orderId = 1048, region = "QC" }), Jordan, InitiatorKind.Human));
        Assert.Equal("ON", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
    }

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task M1b_control_save_then_Clear_by_someone_who_sees_both_regions_applies(Provider p)
    {
        await using var shop = Shop(p, more: JordanOnlyOntario);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("h3.move_then_clear", new { orderId = 1048, region = "QC" }), Priya, InitiatorKind.Human);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Principal.Human("marcus"))).Status);
        Assert.Equal("QC", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Region));
    }

    private (Shop Shop, MovableClock Clock, TimingOutAuthorizer Auth) SweeperHost(Provider p, Action<IServiceCollection>? more = null)
    {
        var clock = new MovableClock();
        var auth = new TimingOutAuthorizer();
        var shop = Shop(p, autoApply: false, extra: s =>
        {
            s.Replace(ServiceDescriptor.Singleton<IVetoableClock>(clock));
            s.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer>(auth));
            s.AddVetoableBackground<ShopDb>(o => { o.Batch = 10; o.Interval = TimeSpan.FromMilliseconds(50); });
            more?.Invoke(s);
        });
        return (shop, clock, auth);
    }

    private static async Task<ChangeSet> ApprovedWithApplyRequested(Shop shop, MovableClock clock, int order, Principal approver)
    {
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = order, note = "n" }), Jordan, InitiatorKind.Human);
        cs = await shop.Vetoable.ApproveAsync(cs.Id, approver);
        var marked = cs with { Version = cs.Version + 1, ApplyRequested = true };
        Assert.True(await store.TryUpdateAsync(marked, cs.Version, new AuditDraft(cs.Id, "ApplyRetryScheduled", "vetoable:system", clock.UtcNow, AuditPayload.Retry(0, "crashed")), [], default));
        return marked;
    }

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task W2a_a_timeout_in_the_user_directory_is_one_failed_attempt_not_a_blocked_sweep(Provider p)
    {
        var (shop, clock, auth) = SweeperHost(p);
        await using var _ = shop;
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var first = await ApprovedWithApplyRequested(shop, clock, 1048, Principal.Human("gone"));
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        var second = await ApprovedWithApplyRequested(shop, clock, 1049, Priya);
        auth.Armed = true;
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();
        for (var i = 0; i < 8; i++) { await sweeper.SweepOnceAsync(default); clock.UtcNow = clock.UtcNow.AddMinutes(10); }
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(second.Id, default))!.Status);
        Assert.Equal(ChangeSetStatus.Failed, (await store.GetAsync(first.Id, default))!.Status);
    }

    [Fact]
    public async Task W2b_the_hosted_sweeper_keeps_running_after_such_a_timeout()
    {
        var (shop, clock, auth) = SweeperHost(Provider.Sqlite);
        await using var _ = shop;
        await ApprovedWithApplyRequested(shop, clock, 1048, Principal.Human("gone"));
        auth.Armed = true;
        var sweeper = shop.Services.GetRequiredService<VetoableSweeper>();
        await sweeper.StartAsync(default);
        await Task.Delay(1000);
        Assert.False(sweeper.ExecuteTask!.IsCompleted);
        await sweeper.StopAsync(default);
        Assert.True(sweeper.ExecuteTask!.IsCompleted); // the host's stop still stops it
    }

    [Fact]
    public async Task D6_a_webhook_timeout_is_a_failed_attempt_and_the_dispatcher_keeps_running()
    {
        var got = new Received();
        var (shop, clock, _) = SweeperHost(Provider.Sqlite, s =>
        {
            s.AddSingleton(got);
            s.AddScoped<IVetoableEffectHandler, TimingOutWebhook>();
            s.AddScoped<IVetoableEffectHandler, EmailHandler>();
        });
        await using var __ = shop;
        shop.Query(db =>
        {
            db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:a-webhook", Kind = "webhook", Description = "x", PayloadJson = "{}" });
            db.Set<OutboxRow>().Add(new OutboxRow { Id = "app:b-email", Kind = "email", Description = "x", PayloadJson = "{}" });
            return db.SaveChanges();
        });
        var dispatcher = shop.Services.GetRequiredService<VetoableDispatcher<ShopDb>>();
        await dispatcher.DispatchOnceAsync(default);
        Assert.Equal(1, shop.Query(db => db.Set<OutboxRow>().Single(o => o.Id == "app:a-webhook").Attempts));
        await dispatcher.StartAsync(default);
        await Task.Delay(1000);
        Assert.False(dispatcher.ExecuteTask!.IsCompleted);
        await dispatcher.StopAsync(default);
    }

    [Fact]
    public void C5b_tenant_foreign_key_plus_identity_key_is_refused_at_startup()
    {
        using var ctx = new TenantFkDb();
        var ex = Assert.Throws<InvalidOperationException>(() => ModelValidation.ThrowIfUnsupported(ctx.Model));
        Assert.Contains("generated and non-generated parts", ex.Message);
    }

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task W2_a_timeout_inside_apply_is_transient_not_Failed(Provider p)
    {
        await using var shop = Shop(p, autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("h3.times_out_at_apply", new { }), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Final3Service.TimeOut = true;
        try { await Assert.ThrowsAsync<VetoableTransientException>(() => shop.Vetoable.ApplyAsync(cs.Id, Priya)); }
        finally { Final3Service.TimeOut = false; }
        var now = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(cs.Id, default))!;
        Assert.Equal(ChangeSetStatus.Approved, now.Status);
        Assert.Equal(1, now.Attempts);
        Assert.Equal("Delivered", shop.Query(db => db.Orders.Single(o => o.Id == 1048).Status));
    }

    [Theory]
    [MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task K6b_a_context_less_command_that_only_mentions_a_sequence_is_refused(Provider p)
    {
        await using var shop = Shop(p);
        await Assert.ThrowsAnyAsync<Exception>(() => shop.Vetoable.ProposeAsync(shop.Actions.Call("h3.contextless_sequence_text", new { }), Jordan, InitiatorKind.Human));
        Assert.Equal("ON", shop.Query(db => db.TaxRates.Single(t => t.Id == 1).Region));
    }

    [Theory, InlineData(true, false), InlineData(false, true)]
    public async Task T2_SqlServer_a_transaction_interceptor_cannot_write_on_the_runs_connection(bool atSavepoint, bool atCommit)
    {
        var writer = new SameConnectionWriter(atSavepoint, atCommit);
        var use = dbs.Fresh(Provider.SqlServer);
        await using var shop = new Shop(true, useDatabase: use, interceptor: writer);
        try
        {
            var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048, note = "n" }), Jordan, InitiatorKind.Human);
            await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        }
        catch (Exception) { }
        Assert.Equal(0.13m, shop.Query(db => db.TaxRates.Single(t => t.Id == 1).Rate));
    }
}
