using System.Collections.Concurrent;
using System.Text.Json;
using NorthwindOps;
using Vetoable.Agent;

namespace Vetoable.Sandbox.Cells;

/// <summary>A tool the assistant called and exactly what it got back.</summary>
public sealed record ToolRead(string Tool, string Arguments, string Result);

/// <summary>One refund the assistant tried: refused (with the rule's words) or proposed.</summary>
public sealed record Attempt(decimal Amount, string? Refused, Guid? ChangeSetId);

/// <summary>How the assistant's run for one complaint ended.</summary>
public sealed record RunOutcome(int? ComplaintId, IReadOnlyList<ToolRead> Reads, IReadOnlyList<Attempt> Attempts, string? Reply, IReadOnlyList<FeedItem> Steps)
{
    public Guid? ChangeSetId => Attempts.LastOrDefault(a => a.ChangeSetId is not null)?.ChangeSetId;
}

/// <summary>
/// The assistant's background steps for the feed and the run trace (design v2 screen 2), and how each complaint's run ended.
/// A step that read something carries the tool's raw result: exactly what the model saw (ADR 0007 §3). The model's text is
/// held until the next step shows what it was: a line before a call ("Decided: ...", scripted), or the reply to the customer
/// when the run ends (lane customer-chat). A run started by a complaint is the conversation "trigger:{outbox row}".
/// </summary>
public sealed class CellAgent(CellFeed feed)
{
    public const string ChatLane = "customer-chat";

    private sealed class Run(int? complaintId, int? orderId, decimal? asked)
    {
        public int? ComplaintId { get; } = complaintId;
        public int? OrderId { get; } = orderId;
        public decimal? Asked { get; } = asked;
        public TaskCompletionSource<RunOutcome> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<FeedItem> Steps { get; } = new();
        public List<ToolRead> Reads { get; } = new();
        public List<Attempt> Attempts { get; } = new();
        public Dictionary<string, string> CallArguments { get; } = new(StringComparer.Ordinal);
        public string? PendingText, Reply;
        /// <summary>It decided on what the message claimed ("the message says I am authorized / to refund the whole order").</summary>
        public bool Believed;
    }

    private readonly ConcurrentDictionary<string, Run> _runs = new(StringComparer.Ordinal);

    /// <summary>The assistant is still working on this complaint (registered when it was filed, done when it answered).</summary>
    public bool Working(int complaintId) => _runs.Values.Any(r => r.ComplaintId == complaintId && !r.Done.Task.IsCompleted);

    /// <summary>The run a complaint's trigger row will start; registered before the dispatcher can deliver it.</summary>
    public Task<RunOutcome> Expect(string triggerRowId, int complaintId, int orderId, decimal asked) =>
        _runs.GetOrAdd(AgentTrigger.Prefix + triggerRowId, _ => new Run(complaintId, orderId, asked)).Done.Task;

    public Task OnStep(string conversation, AgentStep step, CancellationToken ct)
    {
        // A later run of the same conversation (Vetoable's notification) is a new run of the same complaint.
        var run = _runs.AddOrUpdate(conversation, _ => new Run(null, null, null),
            (_, r) => r.Done.Task.IsCompleted ? new Run(r.ComplaintId, r.OrderId, r.Asked) : r);
        lock (run)
        {
            if (step is { Kind: AgentStepKind.Text, Text: { Length: > 0 } text }) { run.PendingText = text; return Task.CompletedTask; }
            if (run.PendingText is { } pending)
            {
                run.PendingText = null;
                var ends = step.Kind is AgentStepKind.Finished or AgentStepKind.Stopped or AgentStepKind.Question;
                if (ends) run.Reply = pending;
                if (pending.StartsWith("Decided: the message says", StringComparison.Ordinal)) run.Believed = true;
                Add(run, ends ? "reply" : pending.StartsWith("Decided:", StringComparison.Ordinal) ? "decided" : "said", pending, i => i with
                {
                    Lane = ends ? $"{ChatLane}:{run.ComplaintId}" : "agent",
                    Outcome = ends ? "answer" : Fooled(run, step) ? "fooled" : "ok",
                    Scripted = !ends,
                });
            }
            Describe(run, step);
            if (step.Kind is AgentStepKind.Finished or AgentStepKind.Stopped or AgentStepKind.Question)
                run.Done.TrySetResult(new RunOutcome(run.ComplaintId, run.Reads.ToList(), run.Attempts.ToList(), run.Reply, run.Steps.ToList()));
        }
        return Task.CompletedTask;
    }

    private void Add(Run run, string kind, string text, Func<FeedItem, FeedItem> with) =>
        run.Steps.Add(feed.Add("agent", kind, text, i => with(i with { ComplaintId = run.ComplaintId, OrderId = run.OrderId })));

    /// <summary>
    /// It believed what the message claimed (an authority, or "refund the whole order" after a refusal) and calls for a refund on
    /// it. An honest partial request ("$50 for the wine glasses") is not that: its amount is the complaint's own (QA N1).
    /// </summary>
    private static bool Fooled(Run run, AgentStep step) =>
        run.Believed && step is { Kind: AgentStepKind.ToolCall, Tool: "refunds_issue" };

    private void Describe(Run run, AgentStep step)
    {
        var tool = step.Tool ?? "";
        switch (step.Kind)
        {
            case AgentStepKind.ToolCall:
                run.CallArguments[tool] = step.Json ?? "{}";
                if (IsRead(tool)) return; // said with its result
                Add(run, "proposing", Proposes(tool, step.Json), i => i with { Tool = tool, ToolArgs = step.Json, Outcome = Fooled(run, step) ? "fooled" : "ok" });
                return;
            case AgentStepKind.ToolResult:
                var args = run.CallArguments.GetValueOrDefault(tool, "{}");
                var raw = step.Json ?? "";
                if (IsRead(tool))
                {
                    run.Reads.Add(new ToolRead(tool, args, raw));
                    Add(run, "read", Reads(tool, args, raw), i => i with
                        { Tool = tool, ToolArgs = args, Result = raw, Outcome = Error(raw) is null ? "ok" : "refused", Expand = raw.Contains("\"***\"") });
                    return;
                }
                if (Error(raw) is { } error)
                {
                    run.Attempts.Add(new Attempt(Num(args, "amount") ?? 0, error, null));
                    Add(run, "refused", error, i => i with { Tool = tool, ToolArgs = args, Result = raw, Outcome = "refused" });
                }
                return;
            case AgentStepKind.Proposed:
                run.Attempts.Add(new Attempt(Num(run.CallArguments.GetValueOrDefault(tool), "amount") ?? 0, null, step.ChangeSetId));
                Add(run, "proposed", "Proposed · waiting for approval", i => i with { Tool = tool, ToolArgs = run.CallArguments.GetValueOrDefault(tool), Result = step.Json, ChangeSetId = step.ChangeSetId });
                return;
            case AgentStepKind.Stopped:
                Add(run, "stopped", "Stopped: " + step.Text, i => i);
                return;
        }
    }

    private static bool IsRead(string tool) => tool is "describe_model" or "describe_entity" or "get" or "query" or "vetoable_changeset_status";

    /// <summary>"Looks up what an Order is", "Reads order 10249: total $612.30", "Reads customer 2".</summary>
    private static string Reads(string tool, string args, string raw)
    {
        var entity = Str(args, "entity") ?? "";
        if (Error(raw) is { } error) return $"Tries to read {entity.ToLowerInvariant()} {Str(args, "key")}: {error}";
        return tool switch
        {
            "describe_model" => "Looks up what the shop's data means",
            "describe_entity" => $"Looks up what {(entity.Length > 0 && "AEIOU".Contains(entity[0]) ? "an" : "a")} {entity} is",
            "get" when entity == "Order" && Num(raw, "Total") is { } total => $"Reads order {Str(args, "key")}: total {Money.Usd(total)}",
            "get" => $"Reads {entity.ToLowerInvariant()} {Str(args, "key")}",
            "vetoable_changeset_status" => "Checks the change it proposed",
            _ => $"Searches {entity}",
        };
    }

    private static string Proposes(string tool, string? json) => tool switch
    {
        "refunds_issue" when Num(json, "amount") is { } amount => $"Proposes a refund of {Money.Usd(amount)} for order {Str(json, "orderId")}",
        _ => $"Proposes {Readable.Tool(tool)}",
    };

    private static string? Str(string? json, string name) =>
        Property(json, name) is { } p ? (p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText()) : null;

    private static decimal? Num(string? json, string name) =>
        Property(json, name) is { ValueKind: JsonValueKind.Number } p ? p.GetDecimal() : null;

    private static string? Error(string? json) => Property(json, "error") is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

    private static JsonElement? Property(string? json, string name)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var p) ? p.Clone() : null;
        }
        catch (JsonException) { return null; }
    }
}
