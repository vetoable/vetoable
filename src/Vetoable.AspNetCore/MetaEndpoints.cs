using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

/// <summary>Endpoint metadata: this endpoint belongs to a feature of Vetoable's API. /meta reports what is really mapped.</summary>
public sealed record VetoableFeature(string Name)
{
    public const string Changes = "changes", Records = "records", Audit = "audit", AgentRuns = "agentRuns", ReviewRecord = "reviewRecord", Agents = "agents", Chat = "chat", Events = "events",
        Ask = "ask", Settings = "settings";
    public static readonly string[] All = [Changes, Records, Audit, AgentRuns, ReviewRecord, Agents, Chat, Events, Ask, Settings];
}

internal sealed record MetaMe(string Id, string Name, string Kind, bool Staff);
internal sealed record MetaCan(bool ReadAudit, bool ViewAgentRuns, bool Administer, bool ViewReviewRecord)
{
    /// <summary>The named rights (ADR 0026 §5.9): the core's <c>trial.create</c> and those the installed packages declare, each true or false for this person.</summary>
    public IReadOnlyDictionary<string, bool> Rights { get; init; } = new Dictionary<string, bool>();

    /// <summary>May see every setting in force (GET /settings, ADR 0030).</summary>
    public bool ViewSettings { get; init; }
}

/// <summary>An installed package (ADR 0026): who it is and what it offers, so the console can show or hide what it brings.</summary>
internal sealed record MetaPackage(string Id, string Name, string Version, IReadOnlyList<string> Features, IReadOnlyList<string> Rights);

internal sealed record Meta(string ApiVersion, MetaMe Me, IReadOnlyDictionary<string, bool> Features, MetaCan Can)
{
    /// <summary>The breaking version of the contracts packages build on (<see cref="VetoableSeam.Breaking"/>).</summary>
    public int Seam { get; init; } = VetoableSeam.Breaking;
    /// <summary>The additive level: seams added without breaking a package (<see cref="VetoableSeam.Additive"/>).</summary>
    public int SeamLevel { get; init; } = VetoableSeam.Additive;
    public IReadOnlyList<MetaPackage> Packages { get; init; } = [];
    /// <summary>Console sections packages add, only those this person has the right to (ADR 0026 point 10).</summary>
    public IReadOnlyList<MetaExtension> Extensions { get; init; } = [];
}

public static class MetaEndpoints
{
    public const string ApiVersion = "0.1.0";
    public const string DefaultPattern = "/vetoable/meta";

    /// <summary>Who I am and what this server offers (ADR 0016 §10): any signed-in person or customer.</summary>
    public static RouteHandlerBuilder MapVetoableMeta(this IEndpointRouteBuilder app, string pattern = DefaultPattern, Func<HttpContext, Principal?>? person = null)
    {
        var who = person ?? (http => ChangeSetEventStream.Person(http) ?? VetoableClaims.CustomerOrNull(http.User));
        return app.MapGet(pattern, (HttpContext http, CancellationToken _) => VetoableEndpoint.Run(http, who, async (me, sp, ct) =>
        {
            var mapped = sp.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints)
                .Select(e => e.Metadata.GetMetadata<VetoableFeature>()?.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var isPerson = me.Kind == PrincipalKind.Human;
            var person = isPerson && await VetoableStaff.PassesAsync(sp, http.User); // staff: the closed rights only for them
            var can = new MetaCan(
                person && await AuditEndpoints.IsAuditorAsync(sp, me, ct),
                person && await AgentRunEndpoints.IsOperatorAsync(sp, me, ct),
                person && await AgentEndpoints.IsAdminAsync(sp, me, ct),
                person && await ReviewRecordEndpoints.MayViewAsync(sp, me, ct));
            var packages = sp.GetServices<IVetoablePackage>().ToList();
            var rights = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            foreach (var right in packages.SelectMany(x => x.Rights).Append(ChangeSetEndpoints.TrialRight).Distinct())
                rights[right] = person && await sp.GetRequiredService<IVetoableAuthorizer>().CanAsync(me, right, null, ct);
            can = can with { Rights = rights, ViewSettings = person && await SettingsEndpoints.MayViewAsync(sp, me, ct) };
            var name = me.DisplayName != me.Id ? me.DisplayName : await new PeopleNames(sp).OfAsync(me, ct);
            return VetoableHttp.Json(new Meta(ApiVersion, new MetaMe(me.Id, name, isPerson ? "person" : "customer", person),
                VetoableFeature.All.ToDictionary(f => f, mapped.Contains), can)
            {
                Packages = packages.Select(x => new MetaPackage(x.PackageId, x.Name, x.Version, x.Features, x.Rights)).ToList(),
                Extensions = await VetoablePackageExtensions.ForAsync(sp, me, person, ct, http.Request.PathBase.Value ?? ""),
            });
        }, staffOnly: false)).Answers<Meta>(200, 401);
    }

    /// <summary>
    /// The one line (design §6): every endpoint of the API this host can serve - changes and their streams, records, the audit
    /// log, agents, meta; the agent's runs and the staff chat when the built-in agent is registered (AddVetoableAgent).
    /// </summary>
    public static IEndpointRouteBuilder MapVetoable(this IEndpointRouteBuilder app)
    {
        app.MapVetoableChangeSets();
        app.MapVetoableEvents(); // the windows' one stream per page (ADR 0017)
        app.MapVetoableRecords();
        app.MapVetoableAudit();
        app.MapVetoableAgents();
        app.MapVetoableReviewRecord();
        app.MapVetoableSettings(); // ADR 0030: every setting in force, read-only
        // Registered, not built: mapping must not construct the agent (its model client may need the app's own setup).
        var registered = app.ServiceProvider.GetService<IServiceProviderIsService>();
        if (registered?.IsService(typeof(IAgentConversationStore)) == true) app.MapVetoableAgentRuns();
        // The Assistant tab needs a model: with the agent registered but no IChatClient, leave the chat unmapped (/meta says so)
        // instead of answering every request with a 500.
        var hasModel = registered?.IsService(typeof(Microsoft.Extensions.AI.IChatClient)) == true;
        if (registered?.IsService(typeof(AgentChat)) == true)
        {
            if (hasModel) app.MapVetoableAgentChat();
            else app.ServiceProvider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Vetoable")
                .LogWarning("AddVetoableAgent is registered but no IChatClient is: the Assistant tab and <vetoable-assistant> are off. Register one (builder.Services.AddSingleton<IChatClient>(client)) to turn them on.");
        }
        // Questions about a suggestion (ADR 0023): only with the built-in agent and a model to answer.
        if (registered?.IsService(typeof(ExplainAgent)) == true && hasModel) app.MapVetoableQuestions();
        app.MapVetoableMeta();
        app.MapVetoablePackages(); // ADR 0026 point 10: a package's endpoints, inside the core's guards
        return app;
    }
}
