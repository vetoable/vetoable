using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.Sandbox.Cells;
using Vetoable.Sandbox.Identity;

namespace Vetoable.Sandbox.Api;

public sealed record ComplaintView(int Id, int OrderId, decimal AskedRefund, string Text);

/// <summary>
/// GET /sandbox/state (the SPA's SandboxState): everything the screens show, in one answer. LastEventId is read first: open
/// /sandbox/stream from it and nothing is missed (an event already in this snapshot may come again; applying it twice
/// changes nothing).
/// </summary>
public sealed record SandboxState(string CellId, long LastEventId, string Currency, DateTimeOffset CellCreatedAtUtc, int IdleMinutes,
    IReadOnlyList<SandboxPerson> People, IReadOnlyList<OrderRow> Orders, IReadOnlyList<ChangeCard> Changesets, IReadOnlyList<FeedEntry> Feed,
    IReadOnlyList<HistoryEntry> History, IReadOnlyList<ComplaintView> Complaints);

/// <summary>GET /sandbox/agents/runs/{complaintId}: the assistant's work on one complaint, step by step (design v2 screen 2).</summary>
public sealed record AgentRunView(string ComplaintId, int? OrderId, string Agent, string ActingFor, bool ScriptedModel, IReadOnlyList<FeedEntry> Steps);

public static class State
{
    public static async Task<SandboxState> ReadAsync(Cell cell, IServiceProvider services, SandboxOptions options, CancellationToken ct)
    {
        var lastEventId = cell.Events.LastId;
        var db = services.GetRequiredService<OpsContext>();
        var store = services.GetRequiredService<IChangeSetStore>();
        var orders = await CellOrders.ReadAsync(db, ct);
        var complaints = await db.Complaints.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new ComplaintView(c.Id, c.OrderId, c.AskedRefund, c.Text)).ToListAsync(ct);
        var all = await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 200, ct);
        var cards = new List<ChangeCard>();
        foreach (var cs in all) cards.Add(await ChangeCards.CardAsync(services, cs, ct, all));
        var feed = cell.Feed.Snapshot();
        return new SandboxState(cell.Id, lastEventId, "USD", cell.CreatedAtUtc, options.IdleMinutes, SandboxSignIn.People, orders, cards,
            feed.Select(FeedView.Of).OfType<FeedEntry>().ToList(), await HistoryAsync(store, feed, ct), complaints);
    }

    /// <summary>The shop's and the emails' lines from the feed, each step of a change from the audit log, in time order.</summary>
    public static async Task<List<HistoryEntry>> HistoryAsync(IChangeSetStore store, IReadOnlyList<FeedItem> feed, CancellationToken ct)
    {
        var changes = (await store.ListAsync(Enum.GetValues<ChangeSetStatus>(), 1000, ct)).ToDictionary(c => c.Id);
        string? TitleOf(Guid id) => changes.TryGetValue(id, out var cs)
            ? ChangeCards.Title(cs, cs.RevertOf is { } o ? changes.GetValueOrDefault(o) : null) : null;
        int? OrderOf(Guid id) => changes.TryGetValue(id, out var cs)
            ? ChangeCards.OrderOf(cs.RevertOf is { } o && changes.TryGetValue(o, out var original) ? original : cs) : null;

        var rows = feed.Where(f => f.Lane is "customer" or "email" or "shop")
            .Select(f => new HistoryEntry($"feed-{f.Seq}", f.AtUtc, f.Lane == "email" ? "email" : "shop",
                    f.Lane == "customer"
                        ? f.Amount is > 0 ? $"Customer complained about order {f.OrderId}: \"{f.Text}\" (asks {Money.Usd(f.Amount.Value)})" : $"Customer asked about order {f.OrderId}: \"{f.Text}\""
                        : f.Text,
                    f.ChangeSetId?.ToString(), null, null)
                { OrderId = f.OrderId ?? (f.ChangeSetId is { } id ? OrderOf(id) : null), Change = f.ChangeSetId is { } c ? TitleOf(c) : null })
            .ToList();
        var audit = await store.GetAuditAsync(ct);
        var broken = audit.GroupBy(a => a.ChangeSetId).Select(g => AuditChain.FindBreak(g.ToList())).OfType<long>().ToHashSet();
        foreach (var a in audit)
        {
            var title = TitleOf(a.ChangeSetId);
            rows.Add(new HistoryEntry($"audit-{a.Seq}", a.AtUtc, "change", Step(a, title), a.ChangeSetId.ToString(),
                new AuditLink(a.Seq, a.Hash, a.PrevHash == AuditChain.Genesis ? null : a.PrevHash), Entry(a))
                { Tampered = broken.Contains(a.Seq), OrderId = OrderOf(a.ChangeSetId), Change = title });
        }
        return rows.OrderBy(r => r.At).ThenBy(r => r.Audit?.Seq ?? 0).ToList();
    }

    /// <summary>The assistant's steps for one complaint, replies to the customer included; null when there is no such complaint.</summary>
    public static AgentRunView? Run(Cell cell, int complaintId)
    {
        var feed = cell.Feed.Snapshot();
        var complaint = feed.FirstOrDefault(f => f.Lane == "customer" && f.ComplaintId == complaintId);
        if (complaint is null) return null;
        var steps = feed.Where(f => f.Lane != "customer" && f.Lane != "email" && f.Lane != "shop" && f.ComplaintId == complaintId)
            .Select(FeedView.Of).OfType<FeedEntry>().ToList();
        return new AgentRunView(complaintId.ToString(), complaint.OrderId, "Northwind Assistant", SandboxSignIn.Find("priya")!.Name, ScriptedModel: true, steps);
    }

    /// <summary>"Northwind Assistant for Priya proposed: Refund $49.90 · order 10249", "Nora approved (1 more needed)".</summary>
    private static string Step(AuditEntry a, string? title) => a.Event switch
    {
        "Proposed" => $"{Who(a.ActorId)} proposed: {title}",
        "Stale" => "Stale: the data moved, nothing was applied",
        "Expired" => "Expired: nobody decided in time",
        "Failed" => "Failed: nothing was applied",
        _ => $"{Who(a.ActorId)} {Readable.Event(a.Event)}",
    };

    /// <summary>"priya via agent:assistant" → "Northwind Assistant for Priya"; "nora" → "Nora".</summary>
    private static string Who(string auditId) =>
        auditId.EndsWith(" via agent:assistant", StringComparison.Ordinal) ? "Northwind Assistant for " + Readable.Who(auditId.Split(' ')[0]) : Readable.Who(auditId);

    private static JsonElement Entry(AuditEntry a)
    {
        JsonElement payload;
        try { payload = JsonDocument.Parse(a.PayloadJson).RootElement.Clone(); }
        catch (JsonException) { payload = JsonSerializer.SerializeToElement(a.PayloadJson); }
        return JsonSerializer.SerializeToElement(new { a.Seq, a.ChangeSetId, a.Event, actor = a.ActorId, a.AtUtc, payload, a.PrevHash, a.Hash },
            JsonSerializerOptions.Web);
    }
}
