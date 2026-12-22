using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.AspNetCore;

internal sealed record AgentProfileView(string Id, IReadOnlyList<string> Actions, IReadOnlyList<string>? Entities, string Source)
{
    /// <summary>Its display name (ADR 0016 §18).</summary>
    public string Name { get; init; } = Id;
}
internal sealed record AgentList(IReadOnlyList<AgentProfileView> Items);
internal sealed record AgentCeiling(IReadOnlyList<string> Actions, IReadOnlyList<string>? Entities);
internal sealed record AgentModelField(string Name, string? Description, bool Sensitive, bool ReadOnly);
internal sealed record AgentModelEntity(string Name, string? Description, bool ReadOnly, IReadOnlyList<AgentModelField> Fields, IReadOnlyList<string> Links);
internal sealed record AgentCanPropose(string Action, string Label, int? Approvals);
internal sealed record AgentNotVisible(string Name, string Kind, ServerText Reason);
internal sealed record AgentRawOutput(string DescribeModel, IReadOnlyDictionary<string, string> DescribeEntity);

/// <summary>What an agent sees acting for a person (ADR 0016 §7): the agent's own view and its tools' answers, never a copy.</summary>
internal sealed record AgentSees(string Agent, string Profile, string ActingFor, string ModelHash, AgentCeiling Ceiling, IReadOnlyList<string> Tools,
    IReadOnlyList<AgentModelEntity> Entities, IReadOnlyList<AgentCanPropose> CanPropose, IReadOnlyList<AgentNotVisible> NotVisible, AgentRawOutput Raw)
{
    /// <summary>The agent and the person it acts for, by name (ADR 0016 §18).</summary>
    public string AgentName { get; init; } = Agent;
    public string ActingForName { get; init; } = ActingFor;
}

/// <summary>The agents' window (design window 8): profiles for administrators, and "what it sees acting for me".</summary>
public static class AgentEndpoints
{
    public const string DefaultPrefix = "/vetoable/agents";
    public const string NotInProfile = "not-in-profile", PersonCannotRead = "person-cannot-read", Masked = "masked";

    public static RouteGroupBuilder MapVetoableAgents(this IEndpointRouteBuilder app, string prefix = DefaultPrefix, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? ChangeSetEventStream.Person;
        var g = app.MapGroup(prefix).WithMetadata(new VetoableFeature(VetoableFeature.Agents));
        VetoableStaff.WarnIfOpen(app);

        // HttpContext alone would bind as a RequestDelegate and lose the metadata: the token makes it a handler.
        g.MapGet("", (HttpContext http, CancellationToken _) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            if (!await IsAdminAsync(sp, me, ct)) return VetoableEndpoint.Problem(http, StatusCodes.Status403Forbidden, "Only an administrator sees every agent's profile.");
            var profiles = Profiles(sp);
            var items = profiles.Declared.OrderBy(p => p.AgentId, StringComparer.Ordinal).Select(p => View(p, "declared")).ToList();
            if (profiles.Default is { } d) items.Add(View(d with { AgentId = "*" }, "default"));
            return VetoableHttp.Json(new AgentList(items));
        })).Answers<AgentList>(200, 401, 403);

        g.MapGet("{id}/view", (HttpContext http, string id, string? @for) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            var forMe = @for is null or "me" || @for == me.Id;
            if (!forMe && !await IsAdminAsync(sp, me, ct))
                return VetoableEndpoint.Problem(http, StatusCodes.Status403Forbidden, "Only an administrator sees what an agent sees acting for someone else.");
            // A declared agent by its id; the default profile only as "*" - a made-up id is not an agent (review e2-agents).
            var profiles = Profiles(sp);
            var profile = id == "*" ? profiles.Default : profiles.Declared.FirstOrDefault(p => p.AgentId == id);
            if (profile is null) return VetoableHttp.Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such agent.");
            var subject = forMe ? me : Principal.Human(@for!);
            var seen = await SeesAsync(sp, subject.Via(Principal.Agent(id == "*" ? "agent:default" : id)), profile with { AgentId = id }, ct);
            return VetoableHttp.Json(seen with { Profile = id == "*" ? "default" : "declared" });
        })).Answers<AgentSees>(200, 401, 403, 404);
        return g;
    }

    internal static Task<bool> IsAdminAsync(IServiceProvider sp, Principal me, CancellationToken ct) =>
        me.Kind == PrincipalKind.Human && me.Actor is null ? sp.GetRequiredService<IVetoableAuthorizer>().CanAdministerAsync(me, ct) : Task.FromResult(false);

    /// <summary>The profiles, after the authorizer was made: the default authorizer switches the default profile on (ADR 0011 §3).</summary>
    private static AgentProfiles Profiles(IServiceProvider sp)
    {
        _ = sp.GetRequiredService<IVetoableAuthorizer>();
        return sp.GetRequiredService<AgentProfiles>();
    }

    private static AgentProfileView View(AgentProfile p, string source) =>
        new(p.AgentId, p.Actions.Order(StringComparer.Ordinal).ToList(), p.Entities?.Order(StringComparer.Ordinal).ToList(), source)
        {
            Name = source == "default" ? "Any assistant without its own profile" : p.Name is { Length: > 0 } n ? n : AgentProfiles.FromId(p.AgentId),
        };

    /// <summary>
    /// The agent acting for this person: the same AIFunctions it gets (VetoableToolset.CreateTools) and its AgentView model;
    /// what the full model has and the view does not is "not visible", with the reason.
    /// </summary>
    internal static async Task<AgentSees> SeesAsync(IServiceProvider sp, Principal principal, AgentProfile profile, CancellationToken ct)
    {
        var model = sp.GetRequiredService<SemanticModel>();
        var toolset = new VetoableToolset(sp, model, new VetoableToolOptions());
        var tools = toolset.CreateTools(principal);
        var seen = await toolset.CreateView(principal).ModelAsync(ct);
        var describe = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in seen.Entities) describe[e.Name] = await CallAsync(tools, "describe_entity", new() { ["entity"] = e.Name }, ct);

        var person = principal.Subject.Id;
        var personName = await new PeopleNames(sp).OfAsync(principal.Subject, ct);
        ServerText Why(string code, string text) => new(code, new Dictionary<string, string> { ["agent"] = profile.AgentId, ["person"] = person }, text);
        var hidden = new List<AgentNotVisible>();
        foreach (var e in model.Entities.Where(e => seen.Entity(e.Name) is null))
            hidden.Add(new(e.Name, "entity", profile.AllowsEntity(e.Name) ? Why(PersonCannotRead, $"{personName} may not read it.") : Why(NotInProfile, "Not in this agent's profile.")));
        foreach (var a in model.Actions.Where(a => a.Name != RevertAction.Name && seen.Actions.All(s => s.Name != a.Name)))
            hidden.Add(new(a.Name, "action", profile.AllowsAction(a.Name) ? Why(PersonCannotRead, $"{personName} may not propose it.") : Why(NotInProfile, "Not in this agent's profile.")));
        foreach (var e in seen.Entities)
            foreach (var f in e.Fields.Where(f => f.Sensitive))
                hidden.Add(new($"{e.Name}.{f.Name}", "field", Why(Masked, "Its values reach the agent as ***; it cannot filter or sort by it.")));

        var registry = sp.GetRequiredService<ActionRegistry>();
        var labels = new PersonCard.Sources(registry, model, null);
        return new AgentSees(profile.AgentId, "declared", person, seen.Hash, new AgentCeiling(profile.Actions.Order(StringComparer.Ordinal).ToList(),
                profile.Entities?.Order(StringComparer.Ordinal).ToList()),
            tools.Select(t => t.Name).ToList(),
            seen.Entities.Select(e => new AgentModelEntity(e.Name, e.Description, e.ReadOnly,
                e.Fields.Select(f => new AgentModelField(f.Name, f.Description, f.Sensitive, f.ReadOnly)).ToList(),
                e.Relationships.Select(r => r.Target).Distinct().ToList())).ToList(),
            seen.Actions.Select(a => new AgentCanPropose(a.Name, PersonCard.ActionLabel(a.Name, labels), registry.ApprovalsOf(a.Name))).ToList(),
            hidden, new AgentRawOutput(await CallAsync(tools, "describe_model", new(), ct), describe))
        {
            AgentName = AuditNames.AgentName(sp.GetService<AgentProfiles>(), profile.AgentId == "*" ? "agent:default" : profile.AgentId),
            ActingForName = personName,
        };
    }

    /// <summary>A tool called as the agent calls it; the text its conversation records (VetoableAgent.AddResult).</summary>
    private static async Task<string> CallAsync(IReadOnlyList<AIFunction> tools, string name, Dictionary<string, object?> args, CancellationToken ct)
    {
        var result = await tools.Single(t => t.Name == name).InvokeAsync(new AIFunctionArguments(args), ct);
        return result is JsonElement e ? e.GetRawText() : JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }
}
