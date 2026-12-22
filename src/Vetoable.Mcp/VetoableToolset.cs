using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.Mcp;

public sealed class VetoableToolOptions
{
    /// <summary>The agent this MCP server serves. Its profile (AddAgentProfile) decides which tools exist at all.</summary>
    public string AgentId { get; set; } = "agent:mcp";

    /// <summary>
    /// The signed-in user the agent acts for (from the request's token, T4.8). Null: the agent acts on its own.
    /// Effective rights are always the user's rights ∩ the agent's profile.
    /// </summary>
    public Func<IServiceProvider, Principal?> ResolveSubject { get; set; } = _ => null;

    /// <summary>Who started the run whose tools these are: an agent (default) or an event trigger (ADR 0008 §4).</summary>
    public InitiatorKind Initiator { get; set; } = InitiatorKind.Agent;

    /// <summary>What the server says about every suggestion of these tools: a trial run, the instructions it used (ADR 0026 point 4). Never from a tool argument.</summary>
    public ProposeOptions? Propose { get; set; }

    /// <summary>
    /// What an option of these tools needs in the app's services, registered by <c>WithVetoableTools</c> itself: the app is not
    /// asked for a line it cannot know about (<c>UseTokenIdentity</c> reads the request through IHttpContextAccessor).
    /// </summary>
    internal Action<IServiceCollection>? Needs { get; set; }
}

/// <summary>
/// The tools agents get: describe_model, describe_entity, query, get, and one tool per allowed action that PROPOSES a ChangeSet.
/// There is deliberately no tool to approve, reject or apply (R2).
/// </summary>
public sealed class VetoableToolset(IServiceProvider services, SemanticModel model, VetoableToolOptions options)
{
    /// <summary>
    /// Tools for one run: this user through this agent (or the agent alone). The built-in agent loop and every other host
    /// that serves several users or agents calls this per run; the MCP server uses the configured AgentId/ResolveSubject.
    /// </summary>
    public IReadOnlyList<AIFunction> CreateTools(Principal principal, InitiatorKind initiator = InitiatorKind.Agent, ProposeOptions? propose = null)
    {
        var agent = principal.ActingAgent ?? throw new ArgumentException("Tools are for agents: pass an agent, or a user via an agent.", nameof(principal));
        if (initiator == InitiatorKind.Human) throw new ArgumentException("Agent tools never propose as a human.", nameof(initiator));
        var subject = principal.Actor is null ? null : principal.Subject;
        return new VetoableToolset(services, model, new VetoableToolOptions { AgentId = agent.Id, ResolveSubject = _ => subject, Initiator = initiator, Propose = propose }).CreateTools();
    }

    /// <summary>The actions these tools stand for (an action's tool is its name with underscores): what a contributor is told about the run.</summary>
    public IReadOnlyList<string> ActionNamesOf(IEnumerable<AIFunction> tools)
    {
        var names = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        return model.Actions.Where(a => names.Contains(ToolName(a.Name))).Select(a => a.Name).ToList();
    }

    public IReadOnlyList<AIFunction> CreateTools()
    {
        var tools = new List<AIFunction>
        {
            new VetoableFunction("describe_model", "Map of the business domain: entities, fields, relationships and actions you may propose.",
                VetoableFunction.Schema([]), async (_, ct) => SemanticModelText.ToMarkdown(await View().ModelAsync(ct))),

            new VetoableFunction("describe_entity", "Details of one entity: fields, types, meaning, constraints, relationships.",
                VetoableFunction.Schema([("entity", "string", "Entity name", true)]),
                async (a, ct) => await View().EntityAsync(Str(a, "entity"), ct)),

            new VetoableFunction("query", $"Find records with structured filters (ops: eq, ne, gt, gte, lt, lte, contains). Max {IVetoableQuery.MaxLimit} rows. Sensitive values are masked.",
                VetoableFunction.Schema([
                    ("entity", "string", "Entity name", true),
                    ("filters", "array", "Items {field, op, value}", false),
                    ("orderBy", "string", null, false),
                    ("descending", "boolean", null, false),
                    ("limit", "integer", null, false)],
                    new Dictionary<string, object> { ["filters"] = FilterSchema }),
                async (a, ct) =>
                {
                    var view = View();
                    var request = new QueryRequest(
                        Str(a, "entity"),
                        Filters(a),
                        a.TryGetValue("orderBy", out var ob) ? ob?.ToString() : null,
                        Json(a, "descending") is { ValueKind: JsonValueKind.True },
                        Json(a, "limit") is { ValueKind: JsonValueKind.Number } l ? l.GetInt32() : 20);
                    var entity = await view.CheckQueryAsync(request, ct);
                    return await view.RowsAsync(entity.Name, await Query().QueryAsync(request with { Entity = entity.Name }, view.Principal, ct), ct);
                }),

            new VetoableFunction("get", "One record by primary key. Sensitive values are masked.",
                VetoableFunction.Schema([("entity", "string", null, true), ("key", "string", null, true)]),
                async (a, ct) =>
                {
                    var view = View();
                    var entity = await view.EntityAsync(Str(a, "entity"), ct);
                    if (view.KeyIsSecret(entity.Name)) return VetoableFunction.Refused("Not found."); // no addressing by a secret key (X16)
                    return await Query().GetAsync(entity.Name, Str(a, "key"), view.Principal, ct) is { } row
                        ? (await view.RowsAsync(entity.Name, [row], ct))[0]
                        : VetoableFunction.Refused("Not found.");
                }),
        };

        tools.Add(new VetoableFunction("vetoable_changeset_status",
            "Status of a change you proposed: waiting, approved, applied, stale, rejected... Optionally wait up to 30 seconds for it to change.",
            VetoableFunction.Schema([("changeSetId", "string", null, true), ("waitSeconds", "integer", "0-30", false)]),
            async (a, ct) =>
            {
                var view = View();
                var id = Guid.TryParse(Str(a, "changeSetId"), out var g) ? g : Guid.Empty;
                var store = services.GetRequiredService<IChangeSetStore>();
                var wait = Math.Clamp(Json(a, "waitSeconds") is { ValueKind: JsonValueKind.Number } w ? w.GetInt32() : 0, 0, 30);
                var cs = await Own(store, id, view.Principal, ct) ?? throw new VetoableException("Change not found.");
                var until = DateTimeOffset.UtcNow.AddSeconds(wait);
                while (DateTimeOffset.UtcNow < until)
                {
                    await Task.Delay(250, ct);
                    if (await Own(store, id, view.Principal, ct) is { } now && now.Version != cs.Version) { cs = now; break; }
                }
                return await view.ChangeSetAsync(cs, ct);
            }));

        foreach (var action in model.Actions.Where(a => a.Name != RevertAction.Name && Profile()?.AllowsAction(a.Name) == true)) // undo is for people (ADR 0009)
            tools.Add(ActionTool(action));
        // Two tools with one name would break every run (sprint 2 retro A6): said once, with the action's name.
        if (tools.GroupBy(t => t.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"Two tools are named '{twice.Key}'. Rename the action so its tool name is unique.");
        // "People can see the details in the log" must be true: every failed call is written there, with its exception.
        var log = services.GetService<ILoggerFactory>()?.CreateLogger(VetoableFunction.LogCategory);
        foreach (var tool in tools.OfType<VetoableFunction>()) tool.Log = log;
        return tools;
    }

    /// <summary>The principal of the current call: the user via this agent, or the agent alone.</summary>
    public Principal Principal()
    {
        var agent = Vetoable.Principal.Agent(options.AgentId);
        return options.ResolveSubject(services) is { } subject ? subject.Via(agent) : agent;
    }

    /// <summary>The view an agent run has for this principal (the built-in agent's notifications use it, ADR 0008 §3).</summary>
    public AgentView CreateView(Principal principal) => new(model, Gate(), principal, ShowRejectReasons(), services.GetService<IRowScopeCheck>());

    /// <summary>A fresh view per call: rights are read at call time.</summary>
    public AgentView View() => new(model, Gate(), Principal(), ShowRejectReasons(), services.GetService<IRowScopeCheck>());

    private bool ShowRejectReasons() => services.GetRequiredService<ChangeSetService>().Options.ShowRejectReasonsToAgents;

    private AgentProfile? Profile()
    {
        _ = services.GetRequiredService<IVetoableAuthorizer>(); // the default authorizer switches the default profile on (ADR 0011 §3)
        return services.GetRequiredService<AgentProfiles>().Find(options.AgentId);
    }

    private PermissionGate Gate() => services.GetRequiredService<ChangeSetService>().Permissions;

    /// <summary>Only changes whose author is this agent's subject (E9); anything else answers like a missing change.</summary>
    private static async Task<ChangeSet?> Own(IChangeSetStore store, Guid id, Principal principal, CancellationToken ct) =>
        await store.GetAsync(id, ct) is { } cs && cs.Author.Id == principal.Id && cs.Author.Actor?.Id == principal.Actor?.Id ? cs : null;

    public static string ToolName(string actionName) => actionName.Replace('.', '_');

    /// <summary>The tools that only read; every other tool of the toolset proposes (an action).</summary>
    public static readonly IReadOnlySet<string> ReadTools = new HashSet<string>(StringComparer.Ordinal)
        { "describe_model", "describe_entity", "query", "get", "vetoable_changeset_status" };

    /// <summary>Names the built-in agent adds; an action may not take them either.</summary>
    public static readonly IReadOnlySet<string> ReservedTools = new HashSet<string>(ReadTools.Append("ask_user"), StringComparer.Ordinal);

    private AIFunction ActionTool(SemanticAction action) => new VetoableFunction(
        ToolName(action.Name),
        $"PROPOSE: {Sentence(action.Description)}Nothing changes until people approve it; you get a ChangeSet id and the diff.",
        VetoableFunction.Schema(action.Parameters.Select(p => (p.Name, VetoableFunction.JsonType(p.Type), p.Description, p.Required))),
        async (args, ct) =>
        {
            var registry = services.GetRequiredService<ActionRegistry>();
            var payload = args.ToDictionary(kv => kv.Key, kv => kv.Value);
            var view = View(); // who is asking comes first: a caller that is refused anyway is not told to fix its arguments
            CheckArgumentShapes(action, registry, args);
            var call = registry.Call(action.Name, payload);
            var principal = view.Principal;
            var cs = await services.GetRequiredService<ChangeSetService>().ProposeAsync(call, principal, options.Initiator, ct, options: options.Propose);
            // Proposed and committed: the answer is finished even if the run's time ends now, so the change never loses its
            // conversation (sprint 2 recheck B7).
            return await view.ChangeSetAsync(cs, CancellationToken.None);
        });

    /// <summary>
    /// The app's description as a sentence before Vetoable's own, with the space between them; nothing when there is none. A full
    /// stop is added unless it ends a sentence already (". ! ? …", also inside a closing quote or bracket) or ends with ":" or ";".
    /// </summary>
    private static string Sentence(string? description)
    {
        if (description?.Trim() is not { Length: > 0 } d) return "";
        var ended = d.TrimEnd('"', '\'', ')', ']', '”', '’', '»');
        return ended.Length > 0 && ended[^1] is '.' or '!' or '?' or '…' || d[^1] is ':' or ';' ? d + " " : d + ". ";
    }

    private IVetoableQuery Query() => services.GetRequiredService<IVetoableQuery>();

    private static readonly string[] FilterOps = ["eq", "ne", "gt", "gte", "lt", "lte", "contains"];

    /// <summary>One item of <c>filters</c>. <c>value</c> has no type on purpose: text, a number, true or false, as the field is.</summary>
    private static readonly Dictionary<string, object> FilterSchema = new()
    {
        ["type"] = "object",
        ["properties"] = new Dictionary<string, object>
        {
            ["field"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Field name" },
            ["op"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = FilterOps },
            ["value"] = new Dictionary<string, object> { ["description"] = "What the field is compared with: text, a number, true or false, as the field is" },
        },
        ["required"] = new[] { "field", "op", "value" }, // null is a value: "is empty"
    };

    private static readonly string FilterShape =
        $"must be an object with 'field' (text), 'op' (one of {string.Join(", ", FilterOps)}) and 'value', like {{\"field\":\"Status\",\"op\":\"eq\",\"value\":\"Open\"}}.";

    /// <summary>
    /// The filters as the agent wrote them, or a sentence it can act on: a wrong shape is its own mistake to fix, so it is told
    /// which item and what an item looks like. Nothing of the exception is in that sentence. Whether the operator fits the field
    /// is the query's to say.
    /// </summary>
    private static List<QueryFilter> Filters(AIFunctionArguments a)
    {
        if (Json(a, "filters") is not { ValueKind: not JsonValueKind.Null } filters) return [];
        if (filters.ValueKind != JsonValueKind.Array) throw new VetoableException($"'filters' must be an array; each item {FilterShape}");
        var list = new List<QueryFilter>();
        foreach (var item in filters.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "field") is not { } field || Text(item, "op") is not { } op || Member(item, "value") is not { } value)
                throw new VetoableException($"Item {list.Count + 1} of 'filters' {FilterShape}");
            list.Add(new QueryFilter(field, op, value));
        }
        return list;

        // Names without regard to case, as these arguments were always read.
        static JsonElement? Member(JsonElement item, string name)
        {
            foreach (var p in item.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }
        static string? Text(JsonElement item, string name) => Member(item, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    }

    /// <summary>
    /// An argument the action's parameter cannot be read from (<c>productId: "one"</c>) is the agent's own mistake to fix: it is told
    /// which argument and what is expected, in the words of the tool's schema, before anything runs. The check reads the argument
    /// exactly as the action's run will; nothing of the exception, of the app's types or of the value is in the sentence. Anything
    /// else that goes wrong is not decided here: the run answers it as before.
    /// </summary>
    private static void CheckArgumentShapes(SemanticAction action, ActionRegistry registry, AIFunctionArguments args)
    {
        if (registry.Actions.FirstOrDefault(a => a.Name == action.Name) is not { } registered) return;
        foreach (var p in registered.Method.GetParameters())
        {
            if (p.ParameterType == typeof(CancellationToken) || !args.TryGetValue(p.Name!, out var raw)) continue;
            var sent = raw is JsonElement e ? e : JsonSerializer.SerializeToElement(raw);
            try { sent.Deserialize(p.ParameterType, VetoableFunction.AgentJson); }
            catch (JsonException) { throw new VetoableException(WrongShape(p, action.Parameters.FirstOrDefault(x => x.Name == p.Name)?.Type, sent)); }
            catch (Exception) { } // not a shape this check can name: the run decides, as before
        }
    }

    private static string WrongShape(System.Reflection.ParameterInfo p, SemanticType? kind, JsonElement sent)
    {
        var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
        var got = sent.ValueKind switch
        {
            JsonValueKind.String => "text",
            JsonValueKind.Number => "a number",
            JsonValueKind.True or JsonValueKind.False => "true or false",
            JsonValueKind.Null => "nothing (null)",
            JsonValueKind.Array => "an array",
            _ => "an object",
        };
        var expected = kind switch
        {
            SemanticType.Integer => sent.ValueKind == JsonValueKind.Number ? "a whole number without a decimal point, like 12" : "a whole number",
            SemanticType.Decimal => "a number",
            SemanticType.Boolean => "true or false",
            SemanticType.String => "text",
            SemanticType.DateTime => type == typeof(DateOnly) ? "a date as text, like 2026-01-31" : "a date as text, like 2026-01-31 or 2026-01-31T12:00:00Z",
            SemanticType.Guid => "an id as text, like 3f2504e0-4f89-11d3-9a0c-0305e82c3301",
            SemanticType.Enum => "one of its allowed names, as text",
            _ => type.IsArray && sent.ValueKind != JsonValueKind.Array ? "an array" : null,
        };
        // An array or an object of the app's own: what is wrong is inside it, and this check cannot say where.
        var sentence = expected is null ? $"Argument '{p.Name}' has a value of the wrong shape." : $"Argument '{p.Name}' must be {expected}; you sent {got}.";
        return sent.ValueKind == JsonValueKind.Null && p.HasDefaultValue ? sentence + " Leave it out to use the default." : sentence;
    }

    private static JsonElement? Json(AIFunctionArguments a, string name) =>
        a.TryGetValue(name, out var v) ? v switch { JsonElement e => e, null => null, _ => JsonSerializer.SerializeToElement(v) } : null;

    private static string Str(AIFunctionArguments a, string name) =>
        Json(a, name) is { } e ? (e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText())
        : throw new VetoableException($"Missing '{name}'.");
}
