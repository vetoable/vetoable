using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.AspNetCore;
using Vetoable.Sandbox.Cells;
using Vetoable.Sandbox.Identity;

namespace Vetoable.Sandbox.Api;

/// <summary>A field before → after. Kind: money (numbers in USD), status, masked (***), text.</summary>
/// <param name="Now">Only on a waiting change, and only when the data moved since it was proposed: the value in the database now.
/// The diff is the proposal as people reviewed it; Now shows what changed under it (approving then finds it stale).</param>
public sealed record FieldRow(string Field, string Label, string Kind, object? Before, object? After, object? Now = null);

/// <summary>The changes to one record: "Order 10249", or "Refund (new)" (Key null) for a row the change creates.</summary>
public sealed record RecordChange(string Entity, string? Key, string Label, bool IsNew, IReadOnlyList<FieldRow> Fields);

public sealed record DecisionView(string By, string Name, DateTimeOffset At, string? Reason);
public sealed record ApproverView(string Id, string Name, string Role);
public sealed record AuthorView(string Id, string Name, bool ViaAssistant);
public sealed record PlannedEmail(string Kind, string To, string Name, string Subject, string Preview);

/// <summary>What each sandbox person may do with this change, as the library's PeopleView says (not decided by the sandbox).</summary>
public sealed record PersonCan(string Id, bool CanApprove, bool CanWithdraw, bool CanRevert);

/// <summary>
/// A change as the SPA's ChangeSet. Status is a word people read (waiting, approved, applied, stale, rejected, withdrawn,
/// taken back, expired, failed). WhyYou says why this many approvals (the policy gives only the number). Event is set on a
/// stream event: the CloudEvent type that moved it.
/// </summary>
public sealed record ChangeCard(Guid Id, string Title, string Status, int Required, IReadOnlyList<DecisionView> Approvals,
    IReadOnlyList<ApproverView> Approvers, AuthorView Author, DateTimeOffset ProposedAt, int? OrderId, IReadOnlyList<RecordChange> Records,
    IReadOnlyList<PlannedEmail> Effects, string? Reason, DecisionView? RejectedBy, Guid? TakesBack, Guid? TakenBackBy)
{
    public string Action { get; init; } = "";
    public string LibraryStatus { get; init; } = "";
    public string WhyYou { get; init; } = "";
    public IReadOnlyList<PersonCan> People { get; init; } = [];
    public long Version { get; init; }
    public string? Event { get; init; }
    /// <summary>The item (order line) a refund is for, by name ("Linen napkins"); null for a refund on the whole order.</summary>
    public string? Item { get; init; }
    public int? OrderLineId { get; init; }
    /// <summary>
    /// Waiting, and the server already knows approving it will apply nothing: data it changes moved since it was proposed (the
    /// fields carry Now). Not something to approve: reject or withdraw it, or ask again.
    /// </summary>
    public bool OutOfDate { get; init; }
    /// <summary>Why nobody is offered Take back on this applied change, in plain words (QA M1); null when it can be taken back.</summary>
    public string? NoTakeBack { get; init; }
}

/// <summary>Turns the library's ChangeSet into the card: one labelling layer, no git words, no code names, no {{ref}}.</summary>
public static partial class ChangeCards
{
    public const string NoTakeBackText =
        "The customer was already emailed about this refund, so it can't be taken back automatically; your app would need to declare an undo action for refunds, such as a reversal.";

    private static readonly HashSet<string> MoneyFields = new(StringComparer.Ordinal) { "Total", "Refunded", "RefundedOnOrder", "Amount", "CreditLimit" };

    public static async Task<ChangeCard> CardAsync(IServiceProvider services, ChangeSet cs, CancellationToken ct, IReadOnlyList<ChangeSet>? all = null)
    {
        var auth = services.GetRequiredService<IVetoableAuthorizer>();
        var vetoable = services.GetRequiredService<ChangeSetService>();
        var store = services.GetRequiredService<IChangeSetStore>();
        all ??= await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 200, ct);
        var people = new List<PersonCan>();
        var approvers = new List<ApproverView>();
        // A change that sent messages (the refund's email) cannot be reverted in the database: the library refuses it at the
        // revert, so the card does not offer it and says why (QA M1). The app could declare an undo action for it instead.
        var noTakeBack = cs.Status == ChangeSetStatus.Applied && (cs.AppliedDiff ?? cs.Diff).Effects.Any(e => e.Kind == "email") ? NoTakeBackText : null;
        foreach (var p in SandboxSignIn.People)
        {
            var view = await PeopleView.ShowAsync(auth, Principal.Human(p.Id), cs, ct, vetoable);
            people.Add(new PersonCan(p.Id, view.CanApprove, view.CanWithdraw, view.CanRevert && noTakeBack is null));
            if (await vetoable.MayApproveAsync(Principal.Human(p.Id), cs, ct)) approvers.Add(new ApproverView(p.Id, p.Name, p.Role));
        }
        var original = cs.RevertOf is { } o ? all.FirstOrDefault(c => c.Id == o) ?? await store.GetAsync(o, ct) : null;
        var diff = cs.AppliedDiff ?? cs.Diff;
        var rejected = cs.Approvals.FirstOrDefault(a => a.Decision == Decision.Reject);
        var items = await ItemsAsync(services, ct);
        var records = diff.Changes.Select(c => Named(Record(c), items)).ToList();
        if (cs.Status == ChangeSetStatus.Pending) records = await WithNowOrAsProposedAsync(services, records, ct);
        if (await OrderStatusAsync(services, cs, ct) is { } computed) records.Add(computed);
        var lineId = LineOf(original ?? cs);
        return new ChangeCard(cs.Id, Title(cs, original), Word(cs.Status), cs.RequiredApprovals,
            cs.Approvals.Where(a => a.Decision == Decision.Approve).Select(Decided).ToList(), approvers,
            Author(cs), cs.CreatedAtUtc, OrderOf(original ?? cs),
            records,
            await PlannedEmails.ForApproversAsync(services, cs, diff, ct),
            cs.Status == ChangeSetStatus.Stale ? "The data changed after this was proposed, so nothing was applied. Propose it again if it is still needed." : cs.StatusReason,
            rejected is null ? null : Decided(rejected), cs.RevertOf, all.FirstOrDefault(c => c.RevertOf == cs.Id)?.Id)
        {
            Action = Readable.Action(cs.Action.ActionName), LibraryStatus = cs.Status.ToString(), WhyYou = WhyYou(cs), People = people, Version = cs.Version,
            OrderLineId = lineId, Item = lineId is { } l && items.TryGetValue(l, out var item) ? item.Product : null,
            OutOfDate = cs.Status == ChangeSetStatus.Pending && records.Any(r => r.Fields.Any(f => f.Now is not null)),
            NoTakeBack = noTakeBack,
        };
    }

    /// <summary>
    /// QA T7: what a refund does to the order's status. No refund writes it (it is read from the lines, OrderRefunds), so the
    /// card shows it as computed, from the data now: for an open refund the status now and after it; for an applied one, now.
    /// Not a real entity, so the out-of-date check never compares it.
    /// </summary>
    private static async Task<RecordChange?> OrderStatusAsync(IServiceProvider services, ChangeSet cs, CancellationToken ct)
    {
        if (cs.Action.ActionName != "refunds.issue" || cs.RevertOf is not null || OrderOf(cs) is not { } orderId) return null;
        var open = cs.Status is ChangeSetStatus.Pending or ChangeSetStatus.Approved;
        if (!open && cs.Status != ChangeSetStatus.Applied) return null;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
            if (await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct) is not { } order) return null;
            var (refunded, now) = await OrderRefunds.ReadAsync(db, orderId, ct);
            using var args = JsonDocument.Parse(cs.Action.ArgumentsJson);
            var amount = args.RootElement.TryGetProperty("amount", out var a) && a.TryGetDecimal(out var d) ? d : 0m;
            return open
                ? new RecordChange("Order status", orderId.ToString(CultureInfo.InvariantCulture), $"Order {orderId} — status after this refund", false,
                    [new FieldRow("Status", "Status", "status", now, OrderRefunds.Status(order, refunded + amount))])
                : new RecordChange("Order status", orderId.ToString(CultureInfo.InvariantCulture), $"Order {orderId} — status now", false,
                    [new FieldRow("Status", "Status now", "status", null, now)]);
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException) { return null; }
    }

    /// <summary>The order lines by id, to name items instead of showing "Order line: 6" (QA N6).</summary>
    private static async Task<Dictionary<int, (string Product, int Quantity)>> ItemsAsync(IServiceProvider services, CancellationToken ct)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
            return (await db.OrderLines.AsNoTracking().Select(l => new { l.Id, l.Product, l.Quantity }).ToListAsync(ct))
                .ToDictionary(l => l.Id, l => (l.Product, l.Quantity));
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException) { return []; }
    }

    /// <summary>An order line's record is named after its product; an OrderLineId field is the item, by name.</summary>
    private static RecordChange Named(RecordChange r, Dictionary<int, (string Product, int Quantity)> items)
    {
        string? Name(object? key) => key is not null && int.TryParse(Convert.ToString(key, CultureInfo.InvariantCulture), out var id) && items.TryGetValue(id, out var i) ? i.Product : null;
        var label = r.Entity == "OrderLine" && Name(r.Key) is { } product ? $"{product} ×{items[int.Parse(r.Key!, CultureInfo.InvariantCulture)].Quantity}" : r.Label;
        return r with
        {
            Label = label,
            Fields = r.Fields.Select(f => f.Field == "OrderLineId"
                ? f with { Label = "Item", Kind = "text", Before = f.Before is null ? null : Name(f.Before) ?? f.Before, After = f.After is null ? null : Name(f.After) ?? f.After }
                : f).ToList(),
        };
    }

    /// <summary>
    /// A waiting change shows the diff as it was proposed (that is what people approve, and what the library re-runs and
    /// compares at apply). Where the database has moved since, each such field also carries its value now, so nobody approves
    /// numbers that are gone without being told.
    /// </summary>
    private static async Task<List<RecordChange>> WithNowAsync(IServiceProvider services, List<RecordChange> records, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
        var result = new List<RecordChange>();
        foreach (var r in records)
        {
            var type = r.Key is null ? null : db.Model.GetEntityTypes().FirstOrDefault(t => t.ClrType.Name == r.Entity);
            var pk = type?.FindPrimaryKey()?.Properties.SingleOrDefault();
            object? entity = null;
            if (type is not null && pk is not null)
            {
                try { entity = await db.FindAsync(type.ClrType, [Convert.ChangeType(r.Key, pk.ClrType, CultureInfo.InvariantCulture)], ct); }
                catch (FormatException) { entity = null; }
            }
            if (entity is null) { result.Add(r); continue; }
            var entry = db.Entry(entity);
            result.Add(r with
            {
                Fields = r.Fields.Select(f =>
                {
                    if (entry.Metadata.FindProperty(f.Field) is not { } prop || f.Kind == "masked") return f;
                    var now = Value(f.Field, Convert.ToString(entry.Property(prop.Name).CurrentValue, CultureInfo.InvariantCulture));
                    return Equals(Normal(now), Normal(f.Before)) ? f : f with { Now = now };
                }).ToList(),
            });
        }
        return result;
    }

    /// <summary>The current values are extra information: if the cell's database is busy (a run holds a write lock), show the
    /// diff as proposed rather than fail the whole answer.</summary>
    private static async Task<List<RecordChange>> WithNowOrAsProposedAsync(IServiceProvider services, List<RecordChange> records, CancellationToken ct)
    {
        try { return await WithNowAsync(services, records, ct); }
        catch (System.Data.Common.DbException) { return records; }
        catch (InvalidOperationException) { return records; }
    }

    private static object? Normal(object? v) => v is decimal d ? d.ToString("0.##", CultureInfo.InvariantCulture) : v?.ToString();

    public static string Word(ChangeSetStatus s) => s switch
    {
        ChangeSetStatus.Pending => "waiting",
        ChangeSetStatus.Reverted => "taken back",
        _ => s.ToString().ToLowerInvariant(),
    };

    /// <summary>Why this many approvals, in the screen's words; the number itself is the library's.</summary>
    public static string WhyYou(ChangeSet cs) => (cs.Action.ActionName, cs.RequiredApprovals) switch
    {
        ("refunds.issue", 1) => "Refunds up to $500 need one approval.",
        ("refunds.issue", var n) => $"Refunds over $500 need {(n == 2 ? "two" : n.ToString(CultureInfo.InvariantCulture))} approvals.",
        (_, 1) => "One approval is needed.",
        (_, var n) => $"{n} approvals are needed.",
    };

    private static DecisionView Decided(Approval a) =>
        new(a.ApproverId, SandboxSignIn.Find(a.ApproverId)?.Name ?? Readable.Who(a.ApproverId), a.AtUtc, a.Reason);

    private static AuthorView Author(ChangeSet cs)
    {
        var subject = cs.Author.Subject.Id;
        var name = SandboxSignIn.Find(subject)?.Name ?? Readable.Who(subject);
        return cs.Author.Actor is null ? new(subject, name, false) : new(subject, $"Northwind Assistant for {name}", true);
    }

    /// <summary>"Refund $49.90 · order 10249"; a take-back is named after what it takes back.</summary>
    public static string Title(ChangeSet cs, ChangeSet? original = null)
    {
        if (cs.RevertOf is not null) return "Take back: " + (original is null ? "a change" : Title(original));
        using var args = JsonDocument.Parse(cs.Action.ArgumentsJson);
        var r = args.RootElement;
        return cs.Action.ActionName switch
        {
            "refunds.issue" => $"Refund {Money.Usd(r.GetProperty("amount").GetDecimal())} · order {r.GetProperty("orderId")}",
            "credit.raise" => $"Credit limit {Money.Usd(r.GetProperty("newLimit").GetDecimal())} · customer {r.GetProperty("customerId")}",
            _ => Readable.Action(cs.Action.ActionName),
        };
    }

    public static int? OrderOf(ChangeSet cs)
    {
        using var args = JsonDocument.Parse(cs.Action.ArgumentsJson);
        return args.RootElement.ValueKind == JsonValueKind.Object && args.RootElement.TryGetProperty("orderId", out var o) && o.TryGetInt32(out var id) ? id : null;
    }

    public static int? LineOf(ChangeSet cs)
    {
        using var args = JsonDocument.Parse(cs.Action.ArgumentsJson);
        return args.RootElement.ValueKind == JsonValueKind.Object && args.RootElement.TryGetProperty("orderLineId", out var l) && l.TryGetInt32(out var id) ? id : null;
    }

    public static RecordChange Record(EntityChange c)
    {
        var isNew = c.Kind == ChangeKind.Added;
        return new(c.Entity, isNew ? null : c.Key, isNew ? $"{c.Entity} (new)" : $"{c.Entity} {c.Key}", isNew,
            c.Fields.Where(f => f.Field != "Id").Select(f => new FieldRow(f.Field, Label(f.Field), KindOf(f), Value(f.Field, f.Before), Value(f.Field, f.After))).ToList());
    }

    private static string KindOf(FieldChange f) =>
        f.Before == IVetoableQuery.Masked || f.After == IVetoableQuery.Masked ? "masked"
        : MoneyFields.Contains(f.Field) ? "money" : f.Field == "Status" ? "status" : "text";

    /// <summary>"OrderId" → "Order", "CreditLimit" → "Credit limit".</summary>
    private static string Label(string field)
    {
        var name = field.EndsWith("Id", StringComparison.Ordinal) && field.Length > 2 ? field[..^2] : field;
        var s = Words().Replace(name, " $1").ToLowerInvariant();
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    /// <summary>Money as a number (the SPA formats it in USD); everything else as the library wrote it.</summary>
    private static object? Value(string field, string? value) =>
        value is not null && MoneyFields.Contains(field) && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : value;

    /// <summary>The email as the customer will read it. A row the change creates has no number before apply: said in words.</summary>
    public static PlannedEmail? Email(string payloadJson)
    {
        try
        {
            var email = JsonSerializer.Deserialize<EmailView>(payloadJson, JsonSerializerOptions.Web);
            return email is null ? null : new PlannedEmail("email", ForPeople(email.To), ForPeople(email.Name), ForPeople(email.Subject), ForPeople(email.Body));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>"{{ref Refund +1}}" → "given when applied"; a real key stays as it is; a customer's field (outbox.Field) → *** (ADR 0016 §12).</summary>
    public static string ForPeople(string text) =>
        RefToken().Replace(Vetoable.EffectText.ReplaceFields(text, _ => Vetoable.EffectText.Masked), m => m.Groups["key"].Value.StartsWith('+') ? "given when applied" : m.Groups["key"].Value);

    [GeneratedRegex(@"\{\{ref (?<entity>\S+) (?<key>[^}]+)\}\}")]
    private static partial Regex RefToken();

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex Words();
}
