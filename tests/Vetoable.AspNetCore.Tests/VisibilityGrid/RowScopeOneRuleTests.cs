using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using static Vetoable.AspNetCore.Tests.Visibility.GridWorld;

namespace Vetoable.AspNetCore.Tests.Visibility;

/// <summary>
/// What the visibility grid found on its first run (ADR 0006, the amendment of the grid), each as a test of its own on SQLite, so the
/// fast suites and the nightly mutation run hold it too. The grid itself runs on every provider in Vetoable.Matrix.Tests.
/// Priya is of tenant ON, Nora of tenant QC, Marcus of every tenant; Sam asks.
/// </summary>
public class RowScopeOneRuleTests
{
    private static async Task<(int Status, string Body)> Ask(GridWorld world, Viewer who, string kind)
    {
        var plan = KindNamed(kind).Seed(world);
        return await world.Send(who, HttpMethod.Post, P, new { action = plan.Action, arguments = plan.Args });
    }

    [Fact]
    public async Task Rejecting_and_taking_back_through_the_service_ask_the_rule_approving_asks()
    {
        await using var world = new GridWorld(null);
        var service = world.Shop.Services.GetRequiredService<ChangeSetService>();
        var (priya, nora) = (world.PrincipalOf(A), world.PrincipalOf(B));
        var kind = KindNamed("1-modified-row"); // an order of tenant QC

        var waiting = await world.Make(kind, Pending);
        var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.RejectAsync(waiting.Id, priya, "not mine to say")); // before: rejected
        Assert.Contains("cannot see every row", refused.Message);
        Assert.Equal(ChangeSetStatus.Pending, (await world.Stored(waiting.Id)).Status);
        Assert.Equal(ChangeSetStatus.Rejected, (await service.RejectAsync(waiting.Id, nora, "no")).Status); // the control: her tenant's row

        var applied = await world.Make(kind, Applied);
        refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ProposeRevertAsync(applied.Id, priya)); // before: a take-back was proposed
        Assert.Contains("cannot see every row", refused.Message);
        Assert.Equal(0, world.Shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count(r => r.ActionName == RevertAction.Name)));
        Assert.Equal(applied.Id, (await service.ProposeRevertAsync(applied.Id, nora)).RevertOf);
    }

    [Theory]
    [InlineData("8-join-row-re-pointed-from-B-to-A")] // before: Priya read it, with the key of QC's order as the old value
    [InlineData("8-join-row-re-pointed-from-A-to-B")] // before: Nora read it, with the key of ON's order
    public async Task A_re_pointed_join_row_is_seen_only_by_who_sees_the_end_it_left_and_the_end_it_goes_to(string kind)
    {
        await using var world = new GridWorld(null);
        var service = world.Shop.Services.GetRequiredService<ChangeSetService>();
        foreach (var role in new[] { Pending, Applied }) // the stored row holds the old end before the apply and the new one after it
        {
            var moved = await world.Make(KindNamed(kind), role);
            var change = Assert.Single((await world.Stored(moved.Id)).Diff.Changes);
            Assert.Equal(("OrderPin", ChangeKind.Modified, "OrderId"), (change.Entity, change.Kind, Assert.Single(change.Fields).Field));
            foreach (var tenant in new[] { A, B })
            {
                var (status, body) = await world.Get(tenant, $"{P}/{moved.Id}");
                Assert.True(status == 404, $"{role}, {tenant}: {status} {body}");
                Assert.False(await service.SeesEveryRowAsync(world.PrincipalOf(tenant), await world.Stored(moved.Id)));
            }
            Assert.Equal(200, (await world.Get(Everything, $"{P}/{moved.Id}")).Status);
        }
        // The same for the one who asks: neither tenant's person may move it across.
        Assert.InRange((await Ask(world, A, kind)).Status, 400, 499);
        Assert.InRange((await Ask(world, B, kind)).Status, 400, 499);
    }

    [Fact]
    public async Task A_created_row_whose_scope_reads_a_key_the_app_chose_is_judged_by_that_key()
    {
        await using var world = new GridWorld(null);
        var granted = await world.Make(KindNamed("9-added-row-key-with-plus-comma-backslash-space"), Pending); // UserRole (UserId, Role): the scope reads Role
        Assert.Equal(200, (await world.Get(B, $"{P}/{granted.Id}")).Status); // before: hidden from everyone with a scope, "a key is made at apply"
        Assert.Equal(404, (await world.Get(A, $"{P}/{granted.Id}")).Status);
        Assert.Equal(201, (await Ask(world, B, "9-added-row-key-with-plus-comma-backslash-space")).Status);
        Assert.InRange((await Ask(world, A, "9-added-row-key-with-plus-comma-backslash-space")).Status, 400, 499);
    }

    [Fact]
    public async Task A_change_to_a_row_whose_real_key_starts_with_a_plus_is_found_under_its_record()
    {
        await using var world = new GridWorld(null);
        var revoked = await world.Make(KindNamed("9-removed-row-key-with-plus-comma-backslash-space"), Pending);
        var row = Assert.Single((await world.Stored(revoked.Id)).Diff.Changes);
        Assert.StartsWith("+", row.Key);
        Assert.Contains(new RecordRef(row.Entity, row.Key), RecordRef.Of(await world.Stored(revoked.Id))); // before: taken for a row not made yet, and left out
        var badge = JsonDocument.Parse((await world.Get(Everything, $"/vetoable/records/UserRole/summary?key={Uri.EscapeDataString(row.Key)}")).Body).RootElement;
        Assert.Equal((1, revoked.Id), (badge.GetProperty("waiting").GetInt32(), badge.GetProperty("lastChangeId").GetGuid()));
        Assert.Equal(404, (await world.Get(A, $"/vetoable/records/UserRole/summary?key={Uri.EscapeDataString(row.Key)}")).Status);
        // A row the change creates under "+1" is still no record.
        var hired = await world.Make(KindNamed("2-added-row-judged-in-memory"), Pending);
        Assert.Empty(RecordRef.Of(await world.Stored(hired.Id)));
    }

    [Theory]
    [InlineData("4-join-row-added-between-two-rows-of-B")]
    [InlineData("5-join-row-removed")]
    [InlineData("6-join-row-label-of-A-order-of-B")]
    [InlineData("6-join-row-label-of-B-order-of-A")]
    [InlineData("7-join-row-with-payload-and-own-key")]
    public async Task A_join_row_is_not_written_by_someone_who_does_not_see_both_of_its_ends(string kind)
    {
        await using var world = new GridWorld(null);
        var before = world.Shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count());
        var (status, body) = await Ask(world, A, kind); // before: 201 - a join table declares no scope, so its row was anyone's to change
        Assert.True(status is >= 400 and < 500, $"{status} {body}");
        Assert.Equal(before, world.Shop.Query(db => db.Set<Vetoable.EntityFrameworkCore.ChangeSetRow>().Count()));
        var bothEndsOfB = KindNamed(kind).Owners.All(tenant => tenant == Qc);
        Assert.Equal(bothEndsOfB ? 201 : 422, (await Ask(world, B, kind)).Status); // the control: the one whose rows both ends are
        Assert.Equal(201, (await Ask(world, Everything, kind)).Status);
    }

    // ---- the follow-up to the grid's first review ----

    [Fact]
    public async Task Seeing_every_row_without_the_right_decides_nothing_and_sees_nothing()
    {
        await using var world = new GridWorld(null);
        var service = world.Shop.Services.GetRequiredService<ChangeSetService>();
        var jordan = world.PrincipalOf(Auditor); // every tenant's rows, no right to approve
        var kind = KindNamed("1-modified-row");
        var (waiting, approved, applied) = (await world.Make(kind, Pending), await world.Make(kind, Approved), await world.Make(kind, Applied));
        foreach (var refused in new Func<Task>[]
                 {
                     () => service.ApproveAsync(waiting.Id, jordan), () => service.RejectAsync(waiting.Id, jordan, "no"),
                     () => service.ApplyAsync(approved.Id, jordan), () => service.ProposeRevertAsync(applied.Id, jordan),
                 })
            Assert.Contains("may not", (await Assert.ThrowsAsync<VetoableForbiddenException>(refused)).Message);
        foreach (var id in new[] { waiting.Id, approved.Id, applied.Id })
        {
            Assert.False(await service.MaySeeAsync(jordan, await world.Stored(id)));
            Assert.False(await service.MayDecideAsync(jordan, await world.Stored(id)));
            Assert.True(await service.SeesEveryRowAsync(jordan, await world.Stored(id))); // the rows were never the reason
        }
        Assert.True(await service.MayDecideAsync(world.PrincipalOf(B), await world.Stored(waiting.Id))); // the control: the right and the rows
    }

    [Fact]
    public async Task A_button_is_offered_only_for_what_the_service_accepts()
    {
        await using var world = new GridWorld(null);
        var kind = KindNamed("1-modified-row");
        world.Move(MovedAuthor, null); // Robin holds the right to approve and, while proposing, every tenant's rows
        var (waiting, applied) = (await world.Make(kind, Pending, MovedAuthor), await world.Make(kind, Applied, MovedAuthor));
        world.Move(MovedAuthor, On);
        var card = JsonDocument.Parse((await world.Get(MovedAuthor, $"{P}/{applied.Id}")).Body).RootElement; // their own, so they read it
        Assert.False(card.GetProperty("canRevert").GetBoolean()); // before: offered by the right alone, and the click answered 403
        Assert.False(card.GetProperty("canTakeBack").GetBoolean());
        Assert.Equal(403, (await world.Send(MovedAuthor, HttpMethod.Post, $"{P}/{applied.Id}/revert", new { })).Status);
        Assert.False(JsonDocument.Parse((await world.Get(MovedAuthor, $"{P}/{waiting.Id}")).Body).RootElement.GetProperty("canApprove").GetBoolean());
        var hers = JsonDocument.Parse((await world.Get(B, $"{P}/{applied.Id}")).Body).RootElement; // the control: Nora's tenant's row
        Assert.True(hers.GetProperty("canRevert").GetBoolean() && hers.GetProperty("canTakeBack").GetBoolean());
        Assert.Equal(200, (await world.Send(B, HttpMethod.Post, $"{P}/{applied.Id}/revert", new { })).Status);
    }

    [Theory]
    [InlineData("3-removed-row")]
    [InlineData("9-removed-row-key-with-plus-comma-backslash-space")]
    public async Task An_applied_delete_is_still_seen_by_who_saw_the_row_and_can_be_taken_back(string kind)
    {
        await using var world = new GridWorld(null);
        var deleted = await world.Make(KindNamed(kind), Applied); // the row is gone: it is judged by what it was, kept in the change
        Assert.Equal(200, (await world.Get(B, $"{P}/{deleted.Id}")).Status); // before: 404 for everyone but the one who asked
        Assert.Equal(404, (await world.Get(A, $"{P}/{deleted.Id}")).Status);
        Assert.Equal(403, (await world.Send(Author, HttpMethod.Post, $"{P}/{deleted.Id}/revert", new { })).Status); // asks, does not approve
        var back = await world.Send(B, HttpMethod.Post, $"{P}/{deleted.Id}/revert", new { }); // before: nobody could
        Assert.True(back.Status == 200, back.Body);
        var takeBack = JsonDocument.Parse(back.Body).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(404, (await world.Get(A, $"{P}/{takeBack}")).Status);
        await world.Decide(Everything, takeBack, "approve");
        await world.Decide(Everything, takeBack, "apply"); // the row is back
        Assert.Equal(200, (await world.Get(B, $"{P}/{deleted.Id}")).Status);
        // Fails closed: a deleted row of which the change kept nothing is nobody's.
        var rows = world.Shop.Services.GetRequiredService<IRowScopeCheck>();
        var change = (await world.Stored(deleted.Id)).Diff.Changes[0];
        Assert.False(await rows.CanSeeChangeAsync(world.PrincipalOf(B), new EntityChange(change.Entity, change.Key + "9", ChangeKind.Deleted, []), default));
    }

    [Fact]
    public async Task A_take_back_is_hidden_from_who_does_not_see_the_suggestion_it_takes_back()
    {
        await using var world = new GridWorld(null);
        // Renames a ledger of ON and stamps one of QC: the take-back restores only the name, so its own rows are all Priya's.
        var original = await world.Make(KindNamed("14-stamped-only-row-of-B-beside-a-row-of-A"), Applied);
        var takeBack = JsonDocument.Parse((await world.Send(Everything, HttpMethod.Post, $"{P}/{original.Id}/revert", new { })).Body).RootElement.GetProperty("id").GetGuid();
        var stored = await world.Stored(takeBack);
        var service = world.Shop.Services.GetRequiredService<ChangeSetService>();
        Assert.True(await service.SeesEveryRowAsync(world.PrincipalOf(A), stored)); // its own rows are hers...
        Assert.False(await service.MaySeeAsync(world.PrincipalOf(A), stored)); // ...and it names an original she does not see: hidden (before: hers, with revertOf)
        Assert.Equal(404, (await world.Get(A, $"{P}/{takeBack}")).Status);
        Assert.DoesNotContain(original.Id.ToString(), (await world.Get(A, $"{P}?view=all")).Body);
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => service.ApproveAsync(takeBack, world.PrincipalOf(A)));
        Assert.Equal(200, (await world.Get(Everything, $"{P}/{takeBack}")).Status);
    }

    [Fact]
    public async Task The_visibility_seam_answers_no_for_an_assistant_even_one_acting_for_someone_who_sees()
    {
        await using var world = new GridWorld(null);
        var open = await world.Make(KindNamed("11-row-of-an-entity-declared-AllRows"), Pending); // no row scope: every approver sees it
        using var scope = world.Shop.Services.CreateScope();
        var seam = scope.ServiceProvider.GetRequiredService<IVetoableVisibility>();
        Assert.True(await seam.MaySeeAsync(world.PrincipalOf(A), open.Id));
        Assert.False(await seam.MaySeeAsync(world.PrincipalOf(AgentForA), open.Id)); // before: as for Priya
        Assert.False(await seam.MaySeeAsync(Principal.Agent("agent:refunds"), open.Id));
        Assert.Empty(await seam.VisibleAsync(world.PrincipalOf(AgentForA), [open.Id]));
    }

    [Fact]
    public async Task A_placeholder_key_is_marked_by_the_diff_not_read_off_a_plus()
    {
        await using var world = new GridWorld(null);
        var hired = (await world.Stored((await world.Make(KindNamed("2-added-row-judged-in-memory"), Applied)).Id));
        Assert.True(hired.Diff.Changes[0].PlaceholderKey); // "+1" until the database makes the key
        Assert.False(hired.AppliedDiff!.Changes[0].PlaceholderKey);
        var granted = await world.Stored((await world.Make(KindNamed("9-added-row-key-with-plus-comma-backslash-space"), Pending)).Id);
        var row = Assert.Single(granted.Diff.Changes);
        Assert.StartsWith("+", row.Key);
        Assert.False(row.PlaceholderKey); // the app's own key, which happens to start with "+"
        Assert.Contains(new RecordRef(row.Entity, row.Key), RecordRef.Of(granted)); // before: taken for a placeholder
        // A diff stored before the mark: read off the key, and only for a row the change creates.
        Assert.True(RecordRef.IsNotARecordYet(new EntityChange("Courier", "+1", ChangeKind.Added, [])));
        Assert.False(RecordRef.IsNotARecordYet(new EntityChange("UserRole", "+1 555", ChangeKind.Deleted, [])));
        Assert.False(RecordRef.IsNotARecordYet(new EntityChange("UserRole", "+1 555", ChangeKind.Added, []) { PlaceholderKey = false }));
    }

    // ---- the review of the follow-up ----

    [Fact]
    public async Task A_delete_whose_key_exists_again_is_judged_by_the_row_it_deleted_as_well_as_the_row_there_now()
    {
        await using var world = new GridWorld(null);
        var deleted = await world.Make(KindNamed("3-removed-row"), Applied); // an order of tenant QC, gone
        var key = int.Parse((await world.Stored(deleted.Id)).Diff.Changes[0].Key);
        world.Shop.Query(db => { db.Orders.Add(new Vetoable.EntityFrameworkCore.Tests.Order { Id = key, Customer = "someone new", Region = On, Paid = 1m }); return db.SaveChanges(); });
        Assert.Equal(404, (await world.Get(A, $"{P}/{deleted.Id}")).Status); // before: the new row under the old key showed Priya QC's delete
        Assert.Equal(404, (await world.Get(B, $"{P}/{deleted.Id}")).Status); // and the row there now is not Nora's
        Assert.Equal(200, (await world.Get(Everything, $"{P}/{deleted.Id}")).Status);
    }

    [Fact]
    public async Task The_placeholder_mark_is_part_of_the_record_so_a_flip_is_noticed_and_an_old_record_keeps_its_text()
    {
        await using var world = new GridWorld(null);
        var hired = await world.Stored((await world.Make(KindNamed("2-added-row-judged-in-memory"), Pending)).Id);
        Diff With(bool? mark) => hired.Diff with { Changes = [hired.Diff.Changes[0] with { PlaceholderKey = mark }] };
        Assert.Contains("\"p\":true", DiffFingerprint.RecordCanonical(hired.Diff));
        Assert.DoesNotContain("\"p\":", DiffFingerprint.RecordCanonical(With(null))); // a diff stored before the mark: the text it always had
        Assert.NotEqual(DiffFingerprint.RecordOf(hired.Diff), DiffFingerprint.RecordOf(With(false)));
        Assert.Equal(DiffFingerprint.Compute(hired.Diff), DiffFingerprint.Compute(With(false))); // not what was approved: the fingerprint does not move
        var store = world.Shop.Services.GetRequiredService<IChangeSetStore>();
        Assert.True((await AuditVerifier.VerifyAsync(store, hired, default)).Intact);
        Assert.False((await AuditVerifier.VerifyAsync(store, hired with { Diff = With(false) }, default)).Intact); // a stored diff edited to say "a real key"
    }

    [Fact]
    public async Task A_real_key_that_starts_with_a_plus_is_a_record_wherever_people_read_about_it()
    {
        var real = new Diff([new EntityChange("Contact", "+1 555", ChangeKind.Modified, []) { PlaceholderKey = false },
            new EntityChange("Refund", "+1", ChangeKind.Added, []) { PlaceholderKey = true }], []);
        Assert.False(RecordRef.IsNotARecordYet(real, "Contact", "+1 555"));
        Assert.True(RecordRef.IsNotARecordYet(real, "Refund", "+1"));
        Assert.False(RecordRef.IsNotARecordYet(real, "Order", "+7")); // not a row of the diff: an existing record
        // An effect's words: the placeholder reads "the new refund", the real key stays a key (before: "the new contact 1 555").
        Assert.Equal("Tell the new refund and +1 555", EffectText.ForPeople("Tell {{ref Refund +1}} and {{ref Contact +1 555}}", real));
        // The same key text under two entities: the token's entity decides, not the key alone.
        var same = new Diff([new EntityChange("Contact", "+1", ChangeKind.Modified, []) { PlaceholderKey = false }, new EntityChange("Refund", "+1", ChangeKind.Added, []) { PlaceholderKey = true }], []);
        Assert.Equal("Tell +1 about the new refund", EffectText.ForPeople("Tell {{ref Contact +1}} about {{ref Refund +1}}", same));
        // The card's "data changed" words.
        await using var world = new GridWorld(null);
        var fields = new PersonFieldPolicy(world.Shop.Services.GetRequiredService<IVetoableAuthorizer>(), world.PrincipalOf(Everything), world.Shop.Services.GetRequiredService<SemanticModel>());
        var moved = new DataDifference("was", "Contact", "+1 555", false, "Name", "a", "b");
        Assert.Contains("Contact #+1 555 Name", await StaleWords.ForAsync(moved, fields, t => t, null, default, real)); // before: "Contact (new)"
        Assert.Contains("Refund (new)", await StaleWords.ForAsync(moved with { Entity = "Refund", Key = "+1", Field = "Reason" }, fields, t => t, null, default, real));
    }

    [Fact]
    public async Task A_new_row_under_an_old_key_shows_its_tenant_nothing_of_another_tenants_delete_when_the_old_row_cannot_be_judged()
    {
        await using var world = new GridWorld(null);
        // QC's shipment, scoped by a tenant column the class does not have, is deleted and the delete applied.
        var deleted = await world.Make(KindNamed("17-removed-row-scoped-by-a-shadow-column"), Applied);
        var key = Guid.Parse((await world.Stored(deleted.Id)).Diff.Changes[0].Key);
        world.Shop.Query(db => // later, tenant ON has a shipment under the same key
        {
            var shipment = new Vetoable.EntityFrameworkCore.Tests.Shipment { Id = key, OrderId = 1048, CreatedAt = DateTimeOffset.UtcNow };
            db.Shipments.Add(shipment);
            db.Entry(shipment).Property("Tenant").CurrentValue = On;
            return db.SaveChanges();
        });
        // The row that is there is Priya's; the row the delete recorded cannot be judged in memory. Before: the new row answered alone.
        var (card, madeUp) = (await world.Get(A, $"{P}/{deleted.Id}"), Guid.NewGuid());
        Assert.Equal(Probe.Same(await world.Get(A, $"{P}/{madeUp}"), madeUp.ToString()), Probe.Same(card, deleted.Id.ToString()));
        Assert.DoesNotContain(deleted.Id.ToString(), await world.Walk(A, $"{P}?view=all&limit=100&status=Applied"));
        var history = await world.Get(A, $"/vetoable/records/Shipment/history?key={key}"); // the record is hers now; its history holds no such suggestion
        Assert.Equal((200, false), (history.Status, history.Body.Contains(deleted.Id.ToString())));
        Assert.Contains("\"lastChangeId\":null", (await world.Get(A, $"/vetoable/records/Shipment/summary?key={key}")).Body);
        var head = await world.Shop.Services.GetRequiredService<IChangeSetStore>().GetAuditHeadAsync(default);
        await using var events = await SseReader.Ready(world.Shop, A.Id, lastEventId: "0");
        await events.EventsUntil(head);
        Assert.DoesNotContain(deleted.Id.ToString(), events.Raw);
        Assert.Equal(200, (await world.Get(Author, $"{P}/{deleted.Id}")).Status); // the one who asked still sees it
    }
}
