// The SQLite cases of tests/Vetoable.Matrix.Tests/EvidenceOnEveryProvider.cs, run here too: the nightly mutation run cannot start the matrix's
// containers, and these are the only tests of this code that it can run. Keep the two copies the same.
using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests.OnSqlite;

/// <summary>Runs something once, when the action's own UPDATE of an order reaches the database: inside the apply transaction, after apply's first checks.</summary>
public sealed class WhenTheOrderIsWritten : DbCommandInterceptor
{
    public Action? Then;
    private void Check(DbCommand c)
    {
        if (Then is null || !c.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) || !c.CommandText.Contains("Orders", StringComparison.Ordinal)) return;
        var then = Then;
        Then = null;
        then();
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) { Check(c); return base.ReaderExecutingAsync(c, e, r, ct); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) { Check(c); return base.NonQueryExecutingAsync(c, e, r, ct); }
}

/// <summary>
/// ADR 0029 on every provider: what the audit hash covers comes back from the database byte for byte (version 2 writes text as
/// itself, not escaped), each entry keeps its hash version, a verify names what was edited in the stored suggestion, and a right
/// lost inside the apply transaction rolls the data back.
/// </summary>
[Collection("sqlite-db")]
public class EvidenceOnEveryProvider(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus"), Jordan = Principal.Human("jordan");

    /// <summary>What version 1 escaped and version 2 writes as itself, and what a database might change on the way: both forms of é, a character outside the BMP, quotes, the old separator.</summary>
    private const string Reason = "Approved | \"café\" and cafe\u0301 <b>&amp;</b> it's 5+5 \ud83d\ude00 \\ end";

    private static ActionCall Refund(Shop shop, int order, decimal amount) => shop.Actions.Call("refunds.issue", new { orderId = order, amount, reason = "late | \"twice\" \ud83d\ude00" });

    private static async Task<(ChangeSet Applied, ChangeSet Waiting)> Two(Shop shop)
    {
        var viaMcp = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));
        var applied = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 2m), viaMcp, InitiatorKind.Agent);
        await shop.Vetoable.ApproveAsync(applied.Id, Priya, Reason);
        await shop.Vetoable.ApproveAsync(applied.Id, Marcus);
        applied = await shop.Vetoable.ApplyAsync(applied.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status);
        var waiting = await shop.Vetoable.ProposeAsync(Refund(shop, 1049, 5m), Jordan, InitiatorKind.Human, options: new ProposeOptions { IsTrial = true, RunId = "run \"1\"" });
        waiting = await shop.Vetoable.ApproveAsync(waiting.Id, Priya, Reason);
        return (applied, waiting);
    }

    private static async Task<AuditVerifyResult> Verify(Shop shop, Guid id)
    {
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        return AuditVerifier.Verify((await store.GetAsync(id, default))!, await store.GetAuditAsync(id, default));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task What_is_hashed_comes_back_from_the_database_as_written_and_every_entry_keeps_its_version(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var (applied, waiting) = await Two(shop);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var log = await store.GetAuditAsync(default);
        Assert.All(log, e => Assert.Equal(AuditChain.Current, e.HashVersion));
        Assert.Equal([2], shop.Query(db => db.Set<AuditRow>().Select(r => r.HashVersion).Distinct().ToList())); // the column, not a default
        Assert.Null(AuditChain.FindBreak(log)); // recomputed from what the database returned
        foreach (var id in new[] { applied.Id, waiting.Id })
        {
            var one = await Verify(shop, id);
            Assert.True(one.Intact, string.Join("; ", one.Problems.Select(x => x.Text)));
        }
        var all = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.True(all.Intact, string.Join("; ", all.Problems.Select(x => x.Text)));

        var stored = (await store.GetAsync(applied.Id, default))!;
        Assert.Equal(2, DiffFingerprint.VersionOf(stored.Fingerprint));
        Assert.True(DiffFingerprint.Matches(stored.Diff, stored.Fingerprint)); // the stored diff is still the fingerprinted one
        Assert.Equal(Reason, stored.Approvals[0].Reason);
        Assert.All(stored.Approvals, a => Assert.Equal(stored.Fingerprint, a.Fingerprint));
        var approval = (await store.GetAuditAsync(applied.Id, default))[1];
        Assert.Equal(Reason, AuditPayload.Text(approval.PayloadJson, "reason")); // not normalised, not re-escaped
        Assert.Contains("\"reason\":\"Approved | \\\"café\\\" and cafe\u0301 <b>&amp;</b> it's 5+5 \ud83d\ude00 \\\\ end\"", approval.PayloadJson);
        Assert.Equal(stored.Approvals[0].AtUtc, approval.AtUtc); // one time for the decision and its entry, as the database keeps it
        Assert.Equal(stored.Fingerprint, AuditPayload.Text(approval.PayloadJson, "fingerprint"));
    }

    private static void EditStored(Shop shop, Guid id, Action<JsonObject> edit) => shop.Query(db =>
    {
        var row = db.Set<ChangeSetRow>().Single(r => r.Id == id);
        var json = JsonNode.Parse(row.Json)!.AsObject();
        edit(json);
        row.Json = json.ToJsonString();
        row.Status = json["Status"]!.GetValue<string>(); // an editor who keeps the columns in step: what is found is found from the log
        row.IsTrial = json["Origin"]!["IsTrial"]!.GetValue<bool>();
        return db.SaveChanges();
    });

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_verify_names_what_was_edited_in_the_stored_suggestion(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var (applied, waiting) = await Two(shop);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        static JsonNode Field(JsonObject json, string diff) => json[diff]!["Changes"]![0]!["Fields"]![0]!;
        var edits = new (Guid Id, string Element, Action<JsonObject> Edit)[]
        {
            (waiting.Id, AuditElement.Diff, j => Field(j, "Diff")["After"] = "999"),
            (applied.Id, AuditElement.Diff, j => j["Diff"]!["Effects"]![0]!["Description"] = "Refund 2000 for order 1048 to Eve"),
            (waiting.Id, AuditElement.Status, j => j["Status"] = "Approved"),
            (applied.Id, AuditElement.Status, j => j["Status"] = "Reverted"),
            (waiting.Id, AuditElement.Approvals, j => j["Approvals"]![0]!["ApproverId"] = "marcus"),
            (applied.Id, AuditElement.Approvals, j => j["Approvals"]![0]!["Reason"] = "edited"),
            (waiting.Id, AuditElement.Approvals, j => j["Approvals"]!.AsArray().Clear()),
            (applied.Id, AuditElement.AppliedDiff, j => Field(j, "AppliedDiff")["After"] = "999"),
            (applied.Id, AuditElement.AppliedDiff, j => j["AppliedDiff"] = null),
            (waiting.Id, AuditElement.Origin, j => j["Origin"]!["IsTrial"] = false),
            (applied.Id, AuditElement.Origin, j => j["Origin"]!["RunId"] = "run-9"),
            (waiting.Id, AuditElement.RequiredApprovals, j => j["RequiredApprovals"] = 1),
        };
        foreach (var (id, element, edit) in edits)
        {
            var before = shop.Query(db => db.Set<ChangeSetRow>().AsNoTracking().Single(r => r.Id == id));
            EditStored(shop, id, edit);
            var one = await Verify(shop, id);
            Assert.False(one.Intact, element);
            Assert.Null(one.FirstBroken); // the chain was never touched
            Assert.Equal([(AuditProblem.SuggestionChanged, element)], one.Problems.Select(x => (x.Code, x.Element!)).Distinct());
            var all = await AuditVerifier.VerifyAllAsync(store, default);
            Assert.Equal([(id, element)], all.Problems.Where(x => x.Element != AuditElement.StoredCopy).Select(x => (x.ChangeSetId, x.Element!)).Distinct()); // (the record index may differ too)
            shop.Query(db => db.Set<ChangeSetRow>().Where(r => r.Id == id).ExecuteUpdate(s => s.SetProperty(r => r.Json, before.Json).SetProperty(r => r.Status, before.Status).SetProperty(r => r.IsTrial, before.IsTrial)));
        }
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_right_lost_inside_the_apply_transaction_rolls_the_data_back_and_ends_it_as_failed(Provider p)
    {
        var inside = new WhenTheOrderIsWritten();
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), interceptor: inside);
        var cs = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 2m), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        // Priya's right goes away while the action writes: after apply's first check passed, before the suggestion is recorded.
        inside.Then = () => shop.Auth.NoApprove.Add("priya");
        var failed = await shop.Vetoable.ApplyAsync(cs.Id, Marcus);
        Assert.Null(inside.Then); // it did happen inside the run
        Assert.Equal(ChangeSetStatus.Failed, failed.Status);
        Assert.Equal(StatusReasons.ApproverLostRight("priya"), failed.StatusReason);
        Assert.Equal((0m, 0), shop.Query(db => (db.Orders.Single(o => o.Id == 1048).Refunded, db.Refunds.Count()))); // the action's writes are gone
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var chain = await store.GetAuditAsync(cs.Id, default);
        Assert.Equal(["Proposed", "ApprovalAdded", "Approved", "Failed"], chain.Select(e => e.Event));
        Assert.True((await Verify(shop, cs.Id)).Intact);
        Assert.Empty(shop.Query(db => db.Set<OutboxRow>().Where(o => o.ChangeSetId == cs.Id && o.Kind != OutboxRow.EventKind).ToList())); // no effect to deliver

        // With every right in place the same kind of change applies: the check inside does not get in the way.
        shop.Auth.NoApprove.Clear();
        var again = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 3m), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(again.Id, Priya);
        await shop.Vetoable.ApproveAsync(again.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, (await shop.Vetoable.ApplyAsync(again.Id, Marcus)).Status);
        Assert.Equal(3m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_stored_suggestion_edited_after_approval_is_refused_at_apply_and_nothing_is_written(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var bigger = Refund(shop, 1048, 19m); // what the editor wants applied instead of the 2 that two people approved
        var edits = new (string Element, Action<JsonObject> Edit)[]
        {
            (AuditElement.Action, j => j["Action"]!["ArgumentsJson"] = bigger.ArgumentsJson),
            (AuditElement.Diff, j => j["Diff"]!["Changes"]!.AsArray().First(c => c!["Entity"]!.GetValue<string>() == "Order")!["Fields"]![0]!["After"] = "19"),
            (AuditElement.Fingerprint, j => j["Fingerprint"] = DiffFingerprint.Compute(Diff.Empty)),
            (AuditElement.Approvals, j => j["Approvals"]![1]!["ApproverId"] = "jordan"),
            (AuditElement.Approvals, j => j["Approvals"]![1]!["Fingerprint"] = DiffFingerprint.Compute(Diff.Empty)),
        };
        foreach (var (element, edit) in edits)
        {
            var cs = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 2m), Jordan, InitiatorKind.Human);
            await shop.Vetoable.ApproveAsync(cs.Id, Priya);
            await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
            EditStored(shop, cs.Id, edit);
            var failed = await shop.Vetoable.ApplyAsync(cs.Id, Priya);
            Assert.Equal((ChangeSetStatus.Failed, StatusReasons.NotWhatTheLogSays([element])), (failed.Status, failed.StatusReason));
            Assert.Equal((0m, 0), shop.Query(db => (db.Orders.Single(o => o.Id == 1048).Refunded, db.Refunds.Count()))); // nothing written
            var last = (await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(cs.Id, default))[^1];
            Assert.Equal(("Failed", $"[\"{element}\"]"), (last.Event, JsonNode.Parse(last.PayloadJson)!["elements"]!.ToJsonString())); // named in the audit
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_verify_compares_the_columns_and_the_record_index_with_the_stored_suggestion(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var (applied, waiting) = await Two(shop);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        Assert.Empty(await ((IStoredCopies)store).CheckCopiesAsync([applied.Id, waiting.Id], default));
        var edits = new (Guid Id, string Copy, Action<ChangeSetRow> Edit)[]
        {
            (waiting.Id, "IsTrial", r => r.IsTrial = false), // a trial counted in the review record as a real suggestion
            (applied.Id, "AgentId", r => r.AgentId = "agent:refunds"),
            (applied.Id, "ActionName", r => r.ActionName = "orders.hold"),
            (waiting.Id, "AuthorId", r => r.AuthorId = "marcus"),
            (waiting.Id, "ExpiresAtTicks", r => r.ExpiresAtTicks = long.MaxValue),
            (waiting.Id, "ApplyDueAtTicks", r => r.ApplyDueAtTicks = 0),
        };
        foreach (var (id, copy, edit) in edits)
        {
            var before = shop.Query(db => db.Set<ChangeSetRow>().AsNoTracking().Single(r => r.Id == id));
            shop.Query(db => { edit(db.Set<ChangeSetRow>().Single(r => r.Id == id)); return db.SaveChanges(); });
            var one = await AuditVerifier.VerifyAsync(store, (await store.GetAsync(id, default))!, default);
            Assert.Equal([(AuditProblem.SuggestionChanged, AuditElement.StoredCopy)], one.Problems.Select(x => (x.Code, x.Element!)));
            Assert.Contains(copy, one.Problems[0].Text);
            Assert.Equal([(id, AuditElement.StoredCopy)], (await AuditVerifier.VerifyAllAsync(store, default)).Problems.Select(x => (x.ChangeSetId, x.Element!)));
            shop.Query(db => { db.Update(before); return db.SaveChanges(); });
        }
        shop.Query(db => db.Set<ChangeSetRecordRow>().Where(r => r.ChangeSetId == applied.Id).ExecuteDelete()); // gone from its records' history
        Assert.Contains("the record index", Assert.Single((await AuditVerifier.VerifyAllAsync(store, default)).Problems).Text);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_verify_sees_a_question_entry_removed_from_the_end_of_a_chain(Provider p)
    {
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p));
        var cs = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 2m), Jordan, InitiatorKind.Human);
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var asked = new Question { Id = Guid.NewGuid(), ChangeSetId = cs.Id, AskedBy = "priya", AskedAtUtc = DateTimeOffset.UtcNow, StatusAtAsk = cs.Status, Text = "why 2?" };
        await shop.Services.GetRequiredService<IQuestionStore>().AskAsync(asked, new AuditDraft(cs.Id, QuestionAudit.Asked, "priya", asked.AskedAtUtc, AuditPayload.Question(asked.Id)), default);
        var chain = await store.GetAuditAsync(cs.Id, default);
        Assert.Equal(new AuditChainHead(cs.Id, 2, chain[1].Seq), await ((IAuditChainHeads)store).GetChainHeadAsync(cs.Id, default));
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);

        shop.Query(db => db.Set<AuditRow>().Where(a => a.Seq == chain[1].Seq).ExecuteDelete()); // moves no version: the chain and the count of versions still agree
        Assert.True(AuditVerifier.Verify(cs, await store.GetAuditAsync(cs.Id, default)).Intact);
        Assert.Equal(AuditProblem.EntriesMissing, Assert.Single((await AuditVerifier.VerifyAsync(store, cs, default)).Problems).Code);
        Assert.Equal([(AuditProblem.EntriesMissing, cs.Id)], (await AuditVerifier.VerifyAllAsync(store, default)).Problems.Select(x => (x.Code, x.ChangeSetId)));
    }

    /// <summary>An authorizer that notes what the host's own ambient state was each time it was asked, and whether a transaction was open.</summary>
    private sealed class Noting(WhenTheOrderIsWritten written) : IVetoableAuthorizer
    {
        public static readonly AsyncLocal<string?> Tenant = new();
        public List<(string? Tenant, bool Inside)> Asked { get; } = [];
        public Task<bool> CanProposeAsync(Principal p, ActionCall a, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct)
        {
            lock (Asked) Asked.Add((Tenant.Value, written.Then is null));
            return Task.FromResult(Tenant.Value == "tenant-7"); // a host that knows nobody without its tenant
        }
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_check_inside_the_transaction_keeps_what_the_host_put_on_the_flow(Provider p)
    {
        var inside = new WhenTheOrderIsWritten { Then = () => { } };
        var auth = new Noting(inside);
        await using var shop = new Shop(autoApply: false, useDatabase: dbs.Fresh(p), interceptor: inside, extra: s => s.AddSingleton<IVetoableAuthorizer>(auth));
        Noting.Tenant.Value = "tenant-7"; // as a host's middleware would: the HTTP context, a tenant, the culture travel the same way
        var cs = await shop.Vetoable.ProposeAsync(Refund(shop, 1048, 2m), Jordan, InitiatorKind.Human);
        await shop.Vetoable.ApproveAsync(cs.Id, Priya);
        await shop.Vetoable.ApproveAsync(cs.Id, Marcus);
        auth.Asked.Clear();
        inside.Then = () => { }; // armed: it is null again once the action has written, inside the apply transaction
        var applied = await shop.Vetoable.ApplyAsync(cs.Id, Marcus);
        Assert.Equal(ChangeSetStatus.Applied, applied.Status); // before: asked with nothing on the flow, "lost the right", Failed for good
        Assert.Contains(auth.Asked, a => a.Inside);
        Assert.All(auth.Asked, a => Assert.Equal("tenant-7", a.Tenant));
        Assert.Equal(2m, shop.Query(db => db.Orders.Single(o => o.Id == 1048).Refunded));
    }
}
