using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace Vetoable.Mcp;

public static class VetoableMcpExtensions
{
    /// <summary>
    /// <c>services.AddMcpServer().WithHttpTransport().WithVetoableTools();</c>
    /// One MCP tool per Vetoable tool; actions only propose, nothing applies without people.
    /// </summary>
    public static IMcpServerBuilder WithVetoableTools(this IMcpServerBuilder builder, Action<VetoableToolOptions>? configure = null)
    {
        var options = new VetoableToolOptions();
        configure?.Invoke(options);
        options.Needs?.Invoke(builder.Services); // what the chosen options need is registered here, not asked of the app
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<VetoableToolset>();
        builder.Services.AddSingleton<IReadOnlyList<McpServerTool>>(sp =>
            sp.GetRequiredService<VetoableToolset>().CreateTools().Select(t => (McpServerTool)new MarksErrors(McpServerTool.Create(t, Annotations(t.Name)))).ToList());

        // Expose each tool as a McpServerTool service so the MCP server lists it.
        foreach (var name in KnownToolNames(builder.Services))
        {
            var toolName = name;
            builder.Services.AddSingleton(sp => sp.GetRequiredService<IReadOnlyList<McpServerTool>>()
                .SingleOrDefault(t => t.ProtocolTool.Name == toolName)
                ?? throw new InvalidOperationException($"MCP tool '{toolName}' was listed at registration but the agent's rights changed since: register the IVetoableAuthorizer and profiles before WithVetoableTools()."));
        }
        return builder;
    }

    /// <summary>
    /// What a client is told about a tool beyond its schema. A reading tool is read-only. An action's tool is not: it writes a
    /// suggestion. It is not destructive either: the suggestion is added beside what exists and the app's data stays as it is
    /// until people approve. It is not idempotent (the default): asking twice makes two suggestions.
    /// </summary>
    private static McpServerToolCreateOptions Annotations(string tool) => VetoableToolset.ReadTools.Contains(tool)
        ? new() { ReadOnly = true }
        : new() { ReadOnly = false, Destructive = false };

    /// <summary>
    /// A refusal or an error is an answer in words (<c>{"error": "..."}</c>); for an MCP client it is also <c>isError</c>, so the
    /// client and its model do not take it for a result. The words are the ones the tool answered, untouched.
    /// </summary>
    private sealed class MarksErrors(McpServerTool inner) : DelegatingMcpServerTool(inner)
    {
        public override async ValueTask<ModelContextProtocol.Protocol.CallToolResult> InvokeAsync(
            RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            var outcome = VetoableFunction.Outcome.Value = new VetoableFunction.CallOutcome();
            var result = await base.InvokeAsync(request, cancellationToken);
            if (outcome.IsError) result.IsError = true;
            return result;
        }
    }

    /// <summary>
    /// Tool names are known at registration: the fixed read tools plus one per registered action. What a data adapter's registration
    /// must have put in the services by then, as instances (ADR 0031 §2): the <see cref="ActionRegistry"/> of the app's own actions,
    /// the <see cref="AgentProfiles"/>, and <see cref="VetoableDefaults"/> when it brings a default profile.
    /// </summary>
    private static IEnumerable<string> KnownToolNames(IServiceCollection services)
    {
        var fixedTools = VetoableToolset.ReadTools;
        var registry = services.Where(d => d.ServiceType == typeof(ActionRegistry)).Select(d => d.ImplementationInstance).OfType<ActionRegistry>().LastOrDefault()
                       ?? throw new InvalidOperationException("Register Vetoable first: call your data adapter's AddVetoable (AddVetoable<TContext>() with EF Core) before WithVetoableTools().");
        var options = services.Where(d => d.ServiceType == typeof(VetoableToolOptions)).Select(d => d.ImplementationInstance).OfType<VetoableToolOptions>().Last();
        var profiles = services.Where(d => d.ServiceType == typeof(AgentProfiles)).Select(d => d.ImplementationInstance).OfType<AgentProfiles>().LastOrDefault();
        var defaults = services.Where(d => d.ServiceType == typeof(VetoableDefaults)).Select(d => d.ImplementationInstance).OfType<VetoableDefaults>().LastOrDefault();
        // A declared profile, else the one line's default profile if the default authorizer is the one registered (ADR 0011 §3).
        var profile = profiles?.Find(options.AgentId) ?? (profiles?.IsEmpty != false ? defaults?.ProfileIfDefaultAuthorizer(services) : null);
        // No profile: no action tools; read tools are listed but the gate refuses every entity.
        return fixedTools.Concat(registry.Actions
            .Where(a => a.Name != RevertAction.Name && profile?.AllowsAction(a.Name) == true)
            .Select(a => VetoableToolset.ToolName(a.Name)));
    }
}
