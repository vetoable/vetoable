using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

public class EfAdapterTests
{
    private static readonly Principal Agent = Principal.Agent("agent:refunds");
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    [Fact]
    public async Task Dry_run_shows_business_diff_and_email_but_changes_nothing()
    {
        await using var shop = new Shop();
        var call = shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "damaged cover" });

        var cs = await shop.Vetoable.ProposeAsync(call, Agent, InitiatorKind.Agent);

        var order = cs.Diff.Changes.Single(c => c.Entity == "Order");
        Assert.Equal("1048", order.Key);
        Assert.Contains(order.Fields, f => f is { Field: "Refunded", Before: "0", After: "20" });
        Assert.Contains(order.Fields, f => f is { Field: "Status", Before: "Delivered", After: "Refunded" });
        var refund = cs.Diff.Changes.Single(c => c.Entity == "Refund");
        Assert.Equal(ChangeKind.Added, refund.Kind);
        Assert.Equal("+1", refund.Key);
        Assert.Contains(cs.Diff.Effects, e => e.Kind == "email" && e.Description.Contains("Sam"));

        // R6: nothing happened in the database.
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(0, shop.Query(db => db.Set<OutboxRow>().Count(o => o.Kind != OutboxRow.EventKind)));
        Assert.Equal(2, cs.RequiredApprovals); // Money
    }

    [Fact]
    public async Task Two_approvals_apply_in_one_transaction_with_outbox_and_audit()
    {
        await using var shop = new Shop();
        var cs = await shop.Vetoable.ProposeAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 20m, reason = "damaged cover" }), Agent, InitiatorKind.Agent);

        await shop.Vetoable.ApproveAsync(cs.Id, Jordan);
        var applied = await shop.Vetoable.ApproveAsync(cs.Id, Priya);

        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        Assert.Equal(20m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        Assert.Equal(1, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(1, shop.Query(db => db.Set<OutboxRow>().Count(o => o.ChangeSetId == cs.Id && o.Kind != OutboxRow.EventKind)));

        var store = (IChangeSetStore)shop.Services.GetService(typeof(IChangeSetStore))!;
        var audit = await store.GetAuditAsync(default);
        Assert.Equal(["Proposed", "ApprovalAdded", "Approved", "Applied"], audit.Where(a => a.ChangeSetId == cs.Id).Select(a => a.Event));
        Assert.Null(AuditChain.FindBreak(audit));
        Assert.Equal(ChangeSetStatus.Applied, (await store.GetAsync(cs.Id, default))!.Status);
    }

    [Fact]
    public async Task Change_made_outside_after_approval_makes_it_stale_and_rolls_back()
    {
        await using var shop = new Shop(autoApply: false);
        var cs = await shop.Vetoable.ProposeAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1049, amount = 30m, reason = "late" }), Agent, InitiatorKind.Agent);
        await shop.Vetoable.ApproveAsync(cs.Id, Jordan);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);

        shop.Query(db => { db.Orders.Single(o => o.Id == 1049).Refunded = 10m; return db.SaveChanges(); });

        var result = await shop.Vetoable.ApplyAsync(cs.Id);

        Assert.Equal(ChangeSetStatus.Stale, result.Status); // R3
        Assert.Equal(10m, shop.Query(db => db.Orders.Single(o => o.Id == 1049).Refunded));
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
        Assert.Equal(0, shop.Query(db => db.Set<OutboxRow>().Count(o => o.Kind != OutboxRow.EventKind)));
    }

    [Fact]
    public async Task Business_rule_violation_is_reported_at_propose_and_nothing_is_stored()
    {
        await using var shop = new Shop();
        await Assert.ThrowsAsync<BusinessRuleException>(() => shop.Vetoable.ProposeAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 500m, reason = "please" }), Agent, InitiatorKind.Agent));
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }

    /// <summary>
    /// The preview's contract, as the dry run page shows it (docs/questions/dry-run-preview-ef-core-change-before-savechanges.md):
    /// the app's own rule comes out as the app threw it, with its words, exactly as from a proposal.
    /// </summary>
    [Fact]
    public async Task Business_rule_violation_comes_out_of_a_preview_as_the_app_threw_it()
    {
        await using var shop = new Shop();
        var rule = await Assert.ThrowsAsync<BusinessRuleException>(() => shop.Vetoable.PreviewAsync(
            shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 500m, reason = "please" }), Agent));
        Assert.Equal("Refund 500 exceeds what was paid for order 1048.", rule.Message);
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }

    [Fact]
    public async Task Outbox_cannot_be_used_outside_an_action_run()
    {
        await using var shop = new Shop();
        var ctx = new VetoableExecutionContext();
        Assert.Throws<InvalidOperationException>(() => ctx.Enqueue("email", "x"));
    }

    [Fact]
    public void Action_signature_hash_is_stable_and_registered()
    {
        var r1 = new ActionRegistry([typeof(OrderService)]);
        var r2 = new ActionRegistry([typeof(OrderService)]);
        Assert.Equal(r1.CurrentSignatureHash("refunds.issue"), r2.CurrentSignatureHash("refunds.issue"));
        Assert.Null(r1.CurrentSignatureHash("unknown"));
        Assert.Equal(ActionCategory.Money, r1.Call("refunds.issue", new { orderId = 1, amount = 1m, reason = "" }).Category);
    }
}

public class CatalogTests
{
    [Fact]
    public void Registry_tells_category_and_approvals_from_code()
    {
        var d = new ActionRegistry([typeof(OrderService)]).Find("refunds.issue")!;
        Assert.Equal((ActionCategory.Money, (int?)2), (d.Category, d.RequiredApprovals));
    }
}

/// <summary>R4 and R5 on the real EF store (these kill the mutants that survived the retro).</summary>
public class EfStoreCasTests
{
    [Fact]
    public async Task Update_with_an_old_version_is_refused_and_writes_nothing()
    {
        await using var shop = new Shop(autoApply: false);
        var store = (IChangeSetStore)shop.Services.GetService(typeof(IChangeSetStore))!;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" }), Principal.Human("jordan"), InitiatorKind.Human);
        AuditDraft Audit(string e) => new(cs.Id, e, "t", DateTimeOffset.UnixEpoch, "{}");

        Assert.True(await store.TryUpdateAsync(cs with { Version = 2, StatusReason = "first" }, 1, Audit("A"), [], default));
        Assert.False(await store.TryUpdateAsync(cs with { Version = 2, StatusReason = "second" }, 1, Audit("B"), [], default));

        Assert.Equal("first", (await store.GetAsync(cs.Id, default))!.StatusReason);
        Assert.DoesNotContain(await store.GetAuditAsync(default), a => a.Event == "B");
    }

    [Fact]
    public async Task Version_is_a_concurrency_token_so_a_race_between_read_and_write_is_caught()
    {
        await using var shop = new Shop();
        using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateScope(shop.Services);
        var db = scope.ServiceProvider.GetService(typeof(ShopDb)) as ShopDb;
        Assert.True(db!.Model.FindEntityType(typeof(ChangeSetRow))!.FindProperty(nameof(ChangeSetRow.Version))!.IsConcurrencyToken);
    }

    [Fact]
    public async Task Runner_rolls_back_the_domain_when_the_changeset_write_loses_R4()
    {
        await using var shop = new Shop();
        var runner = (IApplier)shop.Services.GetService(typeof(IApplier))!;
        var call = shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" });
        var dry = await ((IDryRunner)shop.Services.GetService(typeof(IDryRunner))!).DryRunAsync(call, Principal.Human("jordan"), default);

        var outcome = await runner.ApplyAsync(call, Principal.Human("jordan"), DiffFingerprint.Compute(dry), dry.Replay, [], (_, _) => Task.FromResult(false), default);

        Assert.Equal(ApplyOutcome.Conflict, outcome);
        Assert.Equal(0m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
        Assert.Equal(0, shop.Query(db => db.Refunds.Count()));
    }
}

/// <summary>N14: a write that loses the race between the store's read and its UPDATE is refused, never reported as done.</summary>
public sealed class BumpVersionOnSave : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
{
    public bool Armed;

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
        Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData e, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (Armed && e.Context!.ChangeTracker.Entries<ChangeSetRow>().Any(r => r.State == EntityState.Modified))
        {
            Armed = false;
            var table = e.Context.Model.FindEntityType(typeof(ChangeSetRow))!.GetTableName();
            e.Context.Database.ExecuteSqlRaw($"UPDATE \"{table}\" SET \"Version\" = \"Version\" + 100"); // another instance wins meanwhile
        }
        return base.SavingChangesAsync(e, result, ct);
    }
}

public class EfStoreRaceTests
{
    [Fact]
    public async Task Losing_the_race_after_the_read_is_a_conflict_N14()
    {
        var bump = new BumpVersionOnSave();
        await using var shop = new Shop(autoApply: false, interceptor: bump);
        var store = (IChangeSetStore)shop.Services.GetService(typeof(IChangeSetStore))!;
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "x" }), Principal.Human("jordan"), InitiatorKind.Human);

        bump.Armed = true;
        Assert.False(await store.TryUpdateAsync(cs with { Version = 2, StatusReason = "late" }, 1, new AuditDraft(cs.Id, "Late", "t", DateTimeOffset.UnixEpoch, "{}"), [], default));
        Assert.Null((await store.GetAsync(cs.Id, default))!.StatusReason);
        Assert.DoesNotContain(await store.GetAuditAsync(default), a => a.Event == "Late");
    }
}
