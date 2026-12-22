using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

internal sealed record AgentRunSummary(string Id, string Agent, string? ActingFor, string Kind, DateTimeOffset StartedAtUtc, DateTimeOffset UpdatedAtUtc,
    int Steps, string? LastStep, IReadOnlyList<Guid> Proposed)
{
    /// <summary>The agent and the person it acted for, by name (ADR 0016 §18): "Northwind Assistant", "Sam Ortiz".</summary>
    public string AgentName { get; init; } = Agent;
    public string? ActingForName { get; init; } = ActingFor;
}

internal sealed record AgentRunPage(IReadOnlyList<AgentRunSummary> Items, string? Next);

/// <summary>One run and a page of its steps.</summary>
internal sealed record AgentRun(AgentRunSummary Run, IReadOnlyList<AgentRunStep> Steps, string? Next);

/// <summary>The built-in agent's runs for people (ADR 0016 §6, design window 6): its subject sees them, an operator sees all.</summary>
public static class AgentRunEndpoints
{
    public const string DefaultPrefix = "/vetoable/agents/runs";
    internal const int StepPage = 50;

    public static RouteGroupBuilder MapVetoableAgentRuns(this IEndpointRouteBuilder app, string prefix = DefaultPrefix, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.AgentRuns));
        VetoableStaff.WarnIfOpen(app);

        g.MapGet("", (HttpContext http, bool? mine, string? agent, Guid? changeSet, string? cursor, int? limit) =>
            VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
            {
                if (VetoableEndpoint.Limit(limit) is not { } size) return VetoableEndpoint.BadRequest(http, "limit must be 1 to 100.");
                AgentRunCursor? after = null;
                if (cursor is not null && (after = DecodeRun(cursor)) is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
                // Not an operator: only the runs that acted for this person, whatever was asked.
                var onlyMine = mine == true || !await IsOperatorAsync(sp, me, ct);
                var page = await Store(sp).ListAsync(new AgentRunQuery(size, after, onlyMine ? me : null, agent, changeSet), ct);
                var named = new List<AgentRunSummary>();
                foreach (var c in page) named.Add(await NamedAsync(sp, Summary(c), ct));
                return VetoableHttp.Json(new AgentRunPage(named,
                    page.Count == size ? EncodeRun(new AgentRunCursor(page[^1].CreatedAtUtc, page[^1].Id)) : null));
            })).Answers<AgentRunPage>(200, 400, 401, 403);

        g.MapGet("{id}", (HttpContext http, string id, string? cursor, int? limit) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (VetoableEndpoint.Limit(limit, StepPage, StepPage) is not { } size) return VetoableEndpoint.BadRequest(http, $"limit must be 1 to {StepPage}.");
            var from = cursor is null ? 0 : DecodeStep(cursor);
            if (from is null) return VetoableEndpoint.BadRequest(http, "cursor is not one this server gave.");
            if (await Store(sp).GetAsync(id, ct) is not { } run || !(IsFor(run, me) || await IsOperatorAsync(sp, me, ct)))
                return VetoableHttp.Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such run, or you may not see it.");
            var steps = AgentRunSteps.Of(run);
            var page = steps.Skip(from.Value).Take(size).ToList();
            return VetoableHttp.Json(new AgentRun(await NamedAsync(sp, Summary(run, steps), ct), page, from.Value + size < steps.Count ? EncodeStep(from.Value + size) : null));
        })).Answers<AgentRun>(200, 400, 401, 403, 404);
        return g;
    }

    /// <summary>The run acted for this person (a person's own conversation with the agent, or a trigger on their behalf).</summary>
    internal static bool IsFor(AgentConversation run, Principal me) =>
        run.Principal.Actor is not null && run.Principal.Subject.Id == me.Id && run.Principal.Subject.Kind == me.Kind;

    internal static Task<bool> IsOperatorAsync(IServiceProvider sp, Principal me, CancellationToken ct) =>
        me.Kind == PrincipalKind.Human && me.Actor is null ? sp.GetRequiredService<IVetoableAuthorizer>().CanViewAgentRunsAsync(me, ct) : Task.FromResult(false);

    private static IAgentConversationStore Store(IServiceProvider sp) => sp.GetRequiredService<IAgentConversationStore>();

    private static AgentRunSummary Summary(AgentConversation c) => Summary(c, AgentRunSteps.Of(c));

    /// <summary>The agent and the person by name (ADR 0016 §18).</summary>
    private static async Task<AgentRunSummary> NamedAsync(IServiceProvider sp, AgentRunSummary r, CancellationToken ct) => r with
    {
        AgentName = AuditNames.AgentName(sp.GetService<AgentProfiles>(), r.Agent),
        ActingForName = r.ActingFor is null ? null : await new PeopleNames(sp).OfAsync(Principal.Human(r.ActingFor), ct),
    };

    private static AgentRunSummary Summary(AgentConversation c, IReadOnlyList<AgentRunStep> steps) =>
        new(c.Id, c.Principal.ActingAgent?.Id ?? c.Principal.Id, c.Principal.Actor is null ? null : c.Principal.Subject.Id, c.Kind, c.CreatedAtUtc,
            c.UpdatedAtUtc, steps.Count, steps.Count == 0 ? null : steps[^1].Line(), c.Proposed.ToList());

    internal static string EncodeRun(AgentRunCursor c) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"r{c.StartedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{c.Id}"));

    internal static AgentRunCursor? DecodeRun(string cursor)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor));
            var bar = text.IndexOf('|');
            return text.StartsWith('r') && bar > 1 && long.TryParse(text[1..bar], NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t <= DateTimeOffset.MaxValue.UtcTicks
                ? new AgentRunCursor(new DateTimeOffset(t, TimeSpan.Zero), text[(bar + 1)..]) : null;
        }
        catch (FormatException) { return null; }
    }

    private static string EncodeStep(int index) => Base64Url.EncodeToString(Encoding.ASCII.GetBytes("s" + index.ToString(CultureInfo.InvariantCulture)));

    private static int? DecodeStep(string cursor)
    {
        try
        {
            var text = Encoding.ASCII.GetString(Base64Url.DecodeFromChars(cursor));
            return text.StartsWith('s') && int.TryParse(text[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : null;
        }
        catch (FormatException) { return null; }
    }
}
