// The SQLite cases of tests/Vetoable.Matrix.Tests/StampedFieldsOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>
/// ADR 0028 on every provider: fields the app stamps on every save (a SaveChanges interceptor's time and user, a version token, a
/// constructor that takes the clock) are declared, are not part of the approval, and are still checked.
/// </summary>
[Collection("sqlite-db")]
public class StampedFieldsOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan");
    private static readonly Principal Priya = Principal.Human("priya");

    private (Shop Shop, AuditStamps Audit) Make(Provider p, bool autoApply = true)
    {
        var audit = new AuditStamps { User = "seed" };
        var shop = new Shop(autoApply: autoApply, useDatabase: dbs.Fresh(p), interceptor: audit);
        shop.Query(db => { db.Add(new Ledger { Id = 1, Title = "old" }); return db.SaveChanges(); });
        audit.User = "jordan";
        return (shop, audit);
    }

    private static Task<ChangeSet> Propose(Shop s, string action, object args) => s.Vetoable.ProposeAsync(s.Actions.Call(action, args), Jordan, InitiatorKind.Human);

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_interceptor_that_stamps_time_user_and_a_version_does_not_make_the_change_stale(Provider p)
    {
        var (shop, audit) = Make(p);
        await using var _ = shop;
        var cs = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" }); // dry run as jordan
        var change = cs.Diff.Changes.Single();
        Assert.Contains(change.Fields, f => f is { Field: "Title", Before: "old", After: "new" });
        foreach (var field in new[] { "LastModified", "LastModifiedBy", "Version" }) // not a value: "set when applied"
            Assert.Contains(change.Fields, f => f.Field == field && f.After == "(set when applied)");
        audit.User = "priya"; // the apply runs as the person who clicks
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.Equal("priya", shop.Query(db => db.Ledgers.Single().LastModifiedBy));
        Assert.Contains(done.AppliedDiff!.Changes.Single().Fields, f => f.Field == "LastModifiedBy" && f.After == "priya"); // the real value is kept
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_same_person_writing_twice_is_no_difference_between_the_dry_run_and_the_apply(Provider p)
    {
        var (shop, audit) = Make(p);
        await using var _ = shop;
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync((await Propose(shop, "ledgers.rename", new { id = 1, title = "one" })).Id, Priya)).Status);
        var again = await Propose(shop, "ledgers.rename", new { id = 1, title = "two" }); // the row already says jordan: the dry run writes the same name
        audit.User = "priya"; // the apply writes another
        var done = await shop.Vetoable.ApproveAsync(again.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.Contains(again.Diff.Changes.Single().Fields, f => f.Field == "LastModifiedBy"); // shown either way
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_row_changed_only_in_its_stamped_fields_is_never_dropped_from_the_approval(Provider p)
    {
        // ADR 0028 §3: every row an apply writes is in the approved diff. The values read "(set when applied)" on both sides; the
        // fingerprint is the same in the dry run and in the apply, so the change applies.
        var (shop, _) = Make(p);
        await using var _ = shop;
        shop.Query(db => { db.Add(new Ledger { Id = 2, Title = "other", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) }); return db.SaveChanges(); });
        var cs = await Propose(shop, "ledgers.rename_and_extend_other", new { id = 1, title = "new", otherId = 2 });
        Assert.Equal(["1", "2"], cs.Diff.Changes.Select(c => c.Key).Order()); // the approver is shown both rows
        var other = cs.Diff.Changes.Single(c => c.Key == "2");
        Assert.Contains(other.Fields, f => f is { Field: "ExpiresAt", Before: "(set when applied)", After: "(set when applied)" });
        Assert.DoesNotContain(other.Fields, f => f.Field == "Title"); // nothing but stamps
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.Equal(cs.Fingerprint, done.Fingerprint); // the apply run's diff has the same fingerprint
        Assert.Contains(done.AppliedDiff!.Changes.Single(c => c.Key == "2").Fields, f => f.Field == "ExpiresAt" && f.After is { } at && at != "(set when applied)"); // the real value, kept
        Assert.Equal("other", shop.Query(db => db.Ledgers.Single(l => l.Id == 2).Title)); // nothing but the stamps changed
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_soft_delete_by_a_stamped_time_is_on_the_card_and_so_is_the_restore(Provider p)
    {
        // ADR 0028 §9: "deleted" means DeletedAt is set. Empty to set is a change an approver must see, though the value is "(set when applied)".
        var (shop, _) = Make(p);
        await using var _ = shop;
        shop.Query(db => { db.Add(new Ledger { Id = 2, Title = "other" }); return db.SaveChanges(); });
        var cs = await Propose(shop, "ledgers.rename_and_delete_other", new { id = 1, title = "new", otherId = 2 });
        var other = cs.Diff.Changes.Single(c => c.Key == "2"); // not dropped as "only stamped fields"
        Assert.Contains(other.Fields, f => f is { Field: "DeletedAt", Before: null, After: "(set when applied)" });
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.NotNull(shop.Query(db => db.Ledgers.Single(l => l.Id == 2).DeletedAt));

        var back = await Propose(shop, "ledgers.rename_and_restore_other", new { id = 1, title = "newer", otherId = 2 });
        Assert.Contains(back.Diff.Changes.Single(c => c.Key == "2").Fields, f => f is { Field: "DeletedAt", Before: "(set when applied)", After: null });
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(back.Id, Priya)).Status);
        Assert.Null(shop.Query(db => db.Ledgers.Single(l => l.Id == 2).DeletedAt));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task With_a_deleted_flag_the_row_shows_because_the_flag_is_an_ordinary_field(Provider p)
    {
        var (shop, _) = Make(p);
        await using var _ = shop;
        shop.Query(db => { db.Add(new Contact { Id = 5, Name = "Sam" }); return db.SaveChanges(); });
        var cs = await Propose(shop, "contacts.delete", new { id = 5 });
        var fields = cs.Diff.Changes.Single().Fields;
        Assert.Contains(fields, f => f is { Field: "IsDeleted", Before: "false", After: "true" });
        Assert.Contains(fields, f => f is { Field: "DeletedAt", After: "(set when applied)" });
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_constructor_that_takes_the_clock_does_not_make_an_insert_stale(Provider p)
    {
        var (shop, audit) = Make(p);
        await using var _ = shop;
        var cs = await Propose(shop, "ledgers.open", new { id = 2, title = "second" });
        Assert.Contains(cs.Diff.Changes.Single().Fields, f => f is { Field: "CreatedAt", Before: null, After: "(set when applied)" });
        audit.User = "priya";
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.True(Math.Abs((shop.Query(db => db.Ledgers.Single(l => l.Id == 2).CreatedAt) - DateTimeOffset.UtcNow).TotalMinutes) < 5);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_field_that_is_not_stamped_still_makes_the_change_stale(Provider p)
    {
        var (shop, _) = Make(p, autoApply: false);
        await using var _ = shop;
        var cs = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" });
        shop.Query(db => { db.Ledgers.Single().Title = "someone else"; return db.SaveChanges(); }); // between approval and apply
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        var done = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
        Assert.Equal(ChangeSetStatus.Stale, done.Status);
        Assert.Equal(("Title", "old", "someone else"), (done.Moved!.Field, done.Moved.Proposed ?? "old", done.Moved.Now));
        Assert.Equal("someone else", shop.Query(db => db.Ledgers.Single().Title)); // nothing was applied
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_stamped_field_cannot_carry_an_unapproved_value(Provider p)
    {
        var (shop, audit) = Make(p);
        await using var _ = shop;
        audit.Smuggle = true; // a person who is not part of the change, and a time two days away
        var ex = await Assert.ThrowsAnyAsync<VetoableException>(() => Propose(shop, "ledgers.rename", new { id = 1, title = "new" }));
        Assert.IsType<VetoablePeopleOnlyException>(ex);
        Assert.Contains("stamped as a time", ex.Message);
        Assert.Equal("old", shop.Query(db => db.Ledgers.Single().Title));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_acting_user_comes_from_values_and_is_the_author_never_the_approver(Provider p)
    {
        var (shop, _) = Make(p);
        await using var _ = shop;
        var cs = await Propose(shop, "ledgers.touch", new { id = 1 });
        var done = await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.Equal("jordan", shop.Query(db => db.Ledgers.Single().LastModifiedBy));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_change_with_stamped_fields_is_taken_back(Provider p)
    {
        var (shop, audit) = Make(p);
        await using var _ = shop;
        var cs = await Propose(shop, "ledgers.rename", new { id = 1, title = "new" });
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApproveAsync(cs.Id, Priya)).Status);
        var revert = await shop.Vetoable.ProposeRevertAsync(cs.Id, Jordan);
        audit.User = "priya";
        var done = await shop.Vetoable.ApproveAsync(revert.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.Equal("old", shop.Query(db => db.Ledgers.Single().Title));
    }
}
