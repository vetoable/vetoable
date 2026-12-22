using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using Xunit.Abstractions;

namespace Vetoable.Matrix.Tests;

// Sprint 2 retro, architect's break tests (Matrix project). "Holds_" = safe behaviour (red = hole), "Probe_" = measurement.

public sealed class S2ShopActions(ShopDb db, IVetoableOutbox outbox)
{
    /// <summary>Same save: a refund is moved INTO an order that is deleted in this save (Cascade).</summary>
    [AgentAction("s2b.move_into_deleted")]
    public async Task MoveIntoDeleted(CancellationToken ct)
    {
        db.Remove(new Order { Id = 1049 });                 // target parent deleted first (EF cascades now: nothing points at it yet)
        var r = new Refund { Id = 1, OrderId = 1048, Reason = "seed", Amount = 2m };
        db.Attach(r);
        db.Entry(r).Property(x => x.OrderId).CurrentValue = 1049; // written FK: "moved" to 1049
        db.Remove(new Order { Id = 1048 });                 // old parent deleted too
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Same save: a NEW refund is inserted under an order that is deleted in this save.</summary>
    [AgentAction("s2b.insert_under_deleted")]
    public async Task InsertUnderDeleted(CancellationToken ct)
    {
        db.Remove(new Order { Id = 1049 });
        db.Refunds.Add(new Refund { OrderId = 1049, Amount = 1m, Reason = "new" });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A refund whose receipt carries the agent's note next to a Ref.</summary>
    [AgentAction("s2b.refund_note")]
    public async Task RefundNote(string note, CancellationToken ct)
    {
        var refund = new Refund { OrderId = 1048, Amount = 1m, Reason = "x" };
        db.Refunds.Add(refund);
        await db.SaveChangesAsync(ct);
        outbox.Enqueue("receipt", "note: " + note, JsonSerializer.Serialize(new { refundId = outbox.Ref(refund), note }));
    }
}

public sealed class S2KidActions(J7Db db)
{
    /// <summary>Same save, SetNull: kid 1 moved from parent 10 into parent 20, both parents deleted.</summary>
    [AgentAction("s2b.kid_into_deleted")]
    public async Task KidIntoDeleted(CancellationToken ct)
    {
        db.Remove(new J7Parent { Id = 20 });
        var k = new J7Kid { Id = 1, ParentId = 10, Name = "k" };
        db.Attach(k);
        db.Entry(k).Property(x => x.ParentId).CurrentValue = 20;
        db.Remove(new J7Parent { Id = 10 });
        await db.SaveChangesAsync(ct);
    }
}

[Collection("db")]
public class S2BreakTests(Databases dbs, ITestOutputHelper output)
{
    private static readonly Principal Priya = Principal.Human("priya");
    private static readonly Principal Marcus = Principal.Human("marcus");

    private static string Show(Diff d) =>
        string.Join(" | ", d.Changes.Select(c => $"{c.Entity} {c.Key} {c.Kind}: " + string.Join(", ", c.Fields.Select(f => $"{f.Field} {f.Before}->{f.After}"))));

    private async Task<(ChangeSet? Cs, ChangeSet? Done, string Text)> Run(ChangeSetService v, ActionRegistry reg, string action, object args)
    {
        ChangeSet cs;
        try { cs = await v.ProposeAsync(reg.Call(action, args), Priya, InitiatorKind.Human); }
        catch (Exception ex) { var t = "REFUSED " + ex.GetType().Name + ": " + ex.Message; output.WriteLine(t); return (null, null, t); }
        ChangeSet done;
        try { done = await v.ApproveAsync(cs.Id, Marcus); }
        catch (Exception ex) { var t = Show(cs.Diff) + " => APPROVE THREW " + ex.GetType().Name + ": " + ex.Message; output.WriteLine(t); return (cs, null, t); }
        var text = $"{Show(cs.Diff)} => {done.Status} {done.StatusReason}";
        output.WriteLine(text);
        return (cs, done, text);
    }

    private Shop Shop(Provider p) => new(true, useDatabase: dbs.Fresh(p),
        extra: s => s.AddScoped<S2ShopActions>(), configureVetoable: v => v.AddActions<S2ShopActions>());

    // ---------- cascades: a dependent moved or inserted INTO a parent deleted in the same save ----------

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_cascade_a_row_moved_into_a_parent_deleted_in_the_same_save_is_never_deleted_unseen(Provider p)
    {
        await using var shop = Shop(p);
        shop.Query(db => { db.Refunds.Add(new Refund { OrderId = 1048, Amount = 2m, Reason = "seed" }); return db.SaveChanges(); });
        var (cs, done, text) = await Run(shop.Vetoable, shop.Actions, "s2b.move_into_deleted", new { });
        var exists = shop.Query(db => db.Refunds.Any(r => r.Id == 1));
        output.WriteLine($"{p}: refund 1 exists after: {exists}");
        var shownDeleted = cs?.Diff.Changes.Any(c => c.Entity == "Refund" && c.Kind == ChangeKind.Deleted) == true;
        Assert.True(cs is null || done?.Status != ChangeSetStatus.Applied || exists || shownDeleted, $"{p}: refund 1 deleted unseen: {text}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_cascade_a_row_inserted_under_a_parent_deleted_in_the_same_save_is_never_lost_unseen(Provider p)
    {
        await using var shop = Shop(p);
        var (cs, done, text) = await Run(shop.Vetoable, shop.Actions, "s2b.insert_under_deleted", new { });
        var count = shop.Query(db => db.Refunds.Count());
        output.WriteLine($"{p}: refunds after: {count}");
        var shownAdded = cs?.Diff.Changes.Count(c => c.Entity == "Refund" && c.Kind == ChangeKind.Added) ?? 0;
        Assert.True(cs is null || done?.Status != ChangeSetStatus.Applied || count == shownAdded, $"{p}: shown {shownAdded} new refunds, database has {count}: {text}");
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task Holds_setnull_a_kid_moved_into_a_parent_deleted_in_the_same_save_is_never_nulled_unseen(Provider p)
    {
        var use = dbs.Fresh(p);
        var s = new ServiceCollection();
        s.AddDbContext<J7Db>(o => use(o));
        s.AddSingleton<IVetoableAuthorizer>(new AllowAll());
        s.AddScoped<S2KidActions>();
        s.AddVetoable<J7Db>(v => v.AddActions<S2KidActions>());
        await using var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<J7Db>();
            db.Database.EnsureCreated();
            db.AddRange(new J7Parent { Id = 10, Name = "a" }, new J7Parent { Id = 20, Name = "b" }, new J7Kid { Id = 1, ParentId = 10, Name = "k" });
            db.SaveChanges();
        }
        var (cs, done, text) = await Run(sp.GetRequiredService<ChangeSetService>(), sp.GetRequiredService<ActionRegistry>(), "s2b.kid_into_deleted", new { });
        int? parent;
        using (var scope = sp.CreateScope()) parent = scope.ServiceProvider.GetRequiredService<J7Db>().Set<J7Kid>().Single().ParentId;
        output.WriteLine($"{p}: kid parent after: {parent?.ToString() ?? "null"}");
        var shown = cs?.Diff.Changes.Single(c => c.Entity == "J7Kid").Fields.Single(f => f.Field == "ParentId").After;
        Assert.True(cs is null || done?.Status != ChangeSetStatus.Applied || shown == parent?.ToString(), $"{p}: diff says {shown ?? "null"}, database says {parent?.ToString() ?? "null"}: {text}");
        using (var scope = sp.CreateScope()) await scope.ServiceProvider.GetRequiredService<J7Db>().Database.ForCleanup().EnsureDeletedAsync();
    }

    // ---------- Ref: tokens and markers that come from data ----------

    private static List<OutboxRow> Receipts(Shop shop) =>
        shop.Query(db => db.Set<OutboxRow>().Where(o => o.Kind == "receipt").ToList());

    [Fact]
    public async Task Holds_ref_a_ref_token_typed_by_the_agent_is_delivered_as_typed()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<S2ShopActions>(), configureVetoable: v => v.AddActions<S2ShopActions>());
        ChangeSet cs;
        try { cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("s2b.refund_note", new { note = "{{ref Refund +1}}" }), Priya, InitiatorKind.Human); }
        catch (VetoableException ex) { output.WriteLine("refused: " + ex.Message); return; } // refusing such text is safe too
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        var row = Assert.Single(Receipts(shop));
        output.WriteLine($"shown: {cs.Diff.Effects[0].PayloadJson}  delivered: {row.PayloadJson}");
        output.WriteLine($"description shown: {cs.Diff.Effects[0].Description}  delivered: {row.Description}");
        Assert.Equal("note: {{ref Refund +1}}", row.Description); // (the payload survives only because System.Text.Json escapes '+')
    }

    [Fact]
    public async Task Holds_ref_a_marker_typed_by_the_agent_is_shown_as_typed()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<S2ShopActions>(), configureVetoable: v => v.AddActions<S2ShopActions>());
        var cs = await shop.Vetoable.ProposeAsync(shop.Actions.Call("s2b.refund_note", new { note = "@@vetoable.ref.0@@" }), Priya, InitiatorKind.Human);
        output.WriteLine($"shown: {cs.Diff.Effects[0].Description} / {cs.Diff.Effects[0].PayloadJson}");
        Assert.Equal("@@vetoable.ref.0@@", JsonDocument.Parse(cs.Diff.Effects[0].PayloadJson).RootElement.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Holds_ref_a_marker_typed_by_the_agent_does_not_break_the_proposal()
    {
        await using var shop = new Shop(true, extra: s => s.AddScoped<S2ShopActions>(), configureVetoable: v => v.AddActions<S2ShopActions>());
        var ex = await Record.ExceptionAsync(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("s2b.refund_note", new { note = "@@vetoable.ref.7@@" }), Priya, InitiatorKind.Human));
        output.WriteLine(ex?.Message ?? "proposed");
        Assert.Null(ex);
    }

    [Fact]
    public async Task Holds_ref_outside_a_run_an_unsaved_detached_row_has_no_key()
    {
        await using var shop = new Shop(true);
        using var scope = shop.Services.CreateScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IVetoableOutbox>();
        string? got = null;
        var ex = Record.Exception(() => got = outbox.Ref(new Refund { OrderId = 1048, Amount = 1m, Reason = "ui" }));
        output.WriteLine($"Ref(new Refund) => {got ?? ex?.GetType().Name}");
        Assert.IsType<InvalidOperationException>(ex);
    }
}
