using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Agent;

/// <summary>
/// What keeps an agent from filling approvers' inboxes (ADR 0020 §3-4): proposals per run and per agent in a time window,
/// and an identical change still waiting answered with that change instead of a new card. Refusals are said to the model in
/// words and logged.
/// </summary>
public sealed class AgentProposals(IServiceProvider services, TimeProvider? time = null, ILogger<AgentProposals>? log = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _byAgent = new(StringComparer.Ordinal);

    /// <summary>The agent a proposal counts against: the acting agent, or the principal itself when it is one.</summary>
    public static string AgentOf(Principal p) => p.Actor?.Id ?? p.Id;

    /// <summary>Why this proposing call may not run now - in words for the model - or null.</summary>
    public string? Refusal(Principal principal, AgentLimits limits, int thisRun, string tool)
    {
        string? why = null;
        if (thisRun >= limits.MaxProposalsPerRun)
            why = $"At most {limits.MaxProposalsPerRun} changes per run: ask the person before proposing more.";
        else if (Recent(AgentOf(principal), limits.ProposalWindow) >= limits.MaxProposalsPerAgent)
            why = $"This assistant already proposed {limits.MaxProposalsPerAgent} changes in the last {Words(limits.ProposalWindow)}: " +
                  "wait, or ask a person to look at what is waiting.";
        if (why is not null) log?.LogWarning("Vetoable refused a proposal by {Agent} ({Tool}): {Reason}", AgentOf(principal), tool, why);
        return why;
    }

    /// <summary>A new proposal was made: it counts against its agent's window.</summary>
    public void Counted(Principal principal)
    {
        var list = _byAgent.GetOrAdd(AgentOf(principal), _ => []);
        lock (list) list.Add(_time.GetUtcNow());
    }

    private int Recent(string agent, TimeSpan window)
    {
        if (!_byAgent.TryGetValue(agent, out var list)) return 0;
        var since = _time.GetUtcNow() - window;
        lock (list)
        {
            list.RemoveAll(t => t <= since);
            return list.Count;
        }
    }

    private static string Words(TimeSpan w) =>
        w.TotalHours >= 1 && w.TotalHours % 1 == 0 ? (w.TotalHours == 1 ? "hour" : $"{w.TotalHours:0} hours") : $"{w.TotalMinutes:0} minutes";

    /// <summary>
    /// The change still waiting that this call would only repeat (ADR 0020 §4) - the same author (the same person, of the same
    /// kind, through the same agent), the same action and arguments, a dry run with the same diff fingerprint, and made in
    /// this run (<paramref name="thisRun"/>) or within <paramref name="duplicateWindow"/> - or null: then the call makes a
    /// new card, which shows any older twin.
    /// </summary>
    public async Task<Guid?> SameAsync(Principal author, string tool, IDictionary<string, object?>? args, IReadOnlyCollection<Guid> thisRun,
        TimeSpan duplicateWindow, CancellationToken ct, bool isTrial = false)
    {
        var since = _time.GetUtcNow() - duplicateWindow;
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (sp.GetService<ActionRegistry>() is not { } registry) return null;
        var action = registry.Actions.FirstOrDefault(a => VetoableToolset.ToolName(a.Name) == tool);
        if (action is null) return null;
        ActionCall call;
        try { call = registry.Call(action.Name, (args ?? new Dictionary<string, object?>()).ToDictionary(kv => kv.Key, kv => kv.Value)); }
        catch (Exception) { return null; } // the tool will say what is wrong with the arguments
        var pending = (await sp.GetRequiredService<IChangeSetStore>().ListAsync([ChangeSetStatus.Pending], 500, ct))
            .Where(c => c.IsTrial == isTrial) // a trial suggestion and a real one are never twins: the trial one is never applied
            .Where(c => SameAuthor(c.Author, author) && c.Action.ActionName == call.ActionName && SameJson(c.Action.ArgumentsJson, call.ArgumentsJson))
            .Where(c => thisRun.Contains(c.Id) || c.CreatedAtUtc >= since)
            .ToList();
        if (pending.Count == 0) return null;
        Diff preview;
        try { preview = await sp.GetRequiredService<ChangeSetService>().PreviewAsync(call, author, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; } // a refusal is the tool's to say
        return pending.FirstOrDefault(c => DiffFingerprint.Matches(preview, c.Fingerprint))?.Id; // by the version each stored fingerprint states
    }

    private static bool SameAuthor(Principal a, Principal b) =>
        a.Id == b.Id && a.Kind == b.Kind && a.Actor?.Id == b.Actor?.Id;

    private static bool SameJson(string a, string b)
    {
        try { return JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b)); }
        catch (JsonException) { return a == b; }
    }
}
