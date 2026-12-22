using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Vetoable.EntityFrameworkCore;

public sealed class VetoableBuilder
{
    internal List<Type> ActionServices { get; } = new();
    internal List<(Type Service, string PackageId)> PackageActionServices { get; } = new();
    public VetoableOptions Options { get; set; } = new();
    public AgentProfiles AgentProfiles { get; } = new();
    internal DatabaseDeclarations Database { get; } = new();
    internal RowScopes RowScopes { get; } = new();

    /// <summary>vetoable.json (ADR 0011 §4). Default: the file in the current directory, if there is one.</summary>
    public VetoableJson? Json { get; set; }

    /// <summary>vetoable.json given as text: for tests (ADR 0022); apps use the file.</summary>
    internal VetoableBuilder UseJson(string json) { Json = VetoableJson.Parse(json); return this; }
    public VetoableBuilder UseJsonFile(string path) { Json = VetoableJson.Load(path) ?? throw new FileNotFoundException("vetoable.json not found.", path); return this; }

    /// <summary>Which rows of <typeparamref name="T"/> a person may see and change (ADR 0006).</summary>
    public VetoableBuilder AddRowScope<T>(Func<Principal, System.Linq.Expressions.Expression<Func<T, bool>>> scope) { RowScopes.Add(scope); return this; }

    /// <summary>A child row is in scope when its parent is.</summary>
    public VetoableBuilder AddRowScope<TChild, TParent>(System.Linq.Expressions.Expression<Func<TChild, TParent?>> via) where TParent : class { RowScopes.AddVia(via); return this; }

    /// <summary>Says explicitly that every row of <typeparamref name="T"/> is allowed.</summary>
    public VetoableBuilder AllRows<T>() { RowScopes.AllRows<T>(); return this; }

    /// <summary>
    /// A row scope for one entity that has no class of its own (a many-to-many join table with extra columns, a property bag), by its name
    /// in the model. A join table is always judged by the rows at its two ends; a scope declared here is asked as well, never instead.
    /// </summary>
    public VetoableBuilder AddRowScope(string entity, Func<Principal, System.Linq.Expressions.Expression<Func<Dictionary<string, object>, bool>>> scope) { RowScopes.Add(entity, scope); return this; }

    /// <summary>"No restriction" for one entity that has no class of its own, by its name in the model.</summary>
    public VetoableBuilder AllRows(string entity) { RowScopes.AllRows(entity); return this; }

    /// <summary>Startup fails for any entity without a declared scope or AllRows.</summary>
    public VetoableBuilder RequireRowScope() { RowScopes.Required = true; return this; }

    /// <summary>Lets actions READ (GET, HEAD) from these hosts during a run, e.g. exchange rates. Any other HTTP call is refused (ADR 0012).</summary>
    public VetoableBuilder AllowHttpRead(params string[] hosts) { foreach (var h in hosts) Database.HttpReadHosts.Add(h); return this; }

    /// <summary>
    /// Declares a trigger on <paramref name="table"/> and the tables it writes (ADR 0004 §5). Without this, a trigger on a table
    /// Vetoable actions may write stops startup. The diff then shows "trigger writes ..." and the fact check expects those rows.
    /// </summary>
    public VetoableBuilder MarkTriggerSafe(string table, params string[] writes)
    {
        Database.TriggerSafe[table] = writes;
        return this;
    }

    /// <summary>
    /// Start even if the startup canary finds that a guard does not work in this setup (a profiler wrapping commands, tracing
    /// filters). The weakness is then reported at every start and by <see cref="VetoableHealth"/>; never the default.
    /// </summary>
    public VetoableBuilder AcceptWeakGuard()
    {
        Database.AcceptWeakGuard = true;
        return this;
    }

    /// <summary>What this agent may do at most. Its effective rights are always the user's rights ∩ this profile; without a profile it may do nothing.</summary>
    /// <param name="name">Its name for people ("Northwind Assistant"); without it, one made from the id.</param>
    public VetoableBuilder AddAgentProfile(string agentId, IEnumerable<string> actions, IEnumerable<string>? entities = null, string? name = null)
    {
        AgentProfiles.Add(agentId, actions, entities, name);
        return this;
    }

    /// <summary>
    /// Registers a service of a package whose [AgentAction] methods become actions of that package (ADR 0026 point 6). Each is named
    /// <c>&lt;packageId&gt;.&lt;name&gt;</c> and carries <c>[ActionRight("...")]</c>. They go through the normal path (suggestion, dry run, diff,
    /// approval, apply, audit, take back) but are people's only: never a tool of the built-in agent or MCP, refused when the author is
    /// an agent or acts through one, decided by their named right, and in no agent profile.
    /// </summary>
    public VetoableBuilder AddPackageActions<TService>(string packageId) where TService : class
    {
        if (!VetoablePackageRules.IsValidId(packageId)) throw new InvalidOperationException($"Package id '{packageId}' must be 2 to 24 lower-case letters and digits, starting with a letter.");
        PackageActionServices.Add((typeof(TService), packageId));
        return this;
    }

    /// <summary>Registers a service whose [AgentAction] methods become actions. The service itself must be registered in DI (scoped).</summary>
    public VetoableBuilder AddActions<TService>() where TService : class
    {
        ActionServices.Add(typeof(TService));
        return this;
    }
}
