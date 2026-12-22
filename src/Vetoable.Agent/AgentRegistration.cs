using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.Mcp;

namespace Vetoable.Agent;

public static class AgentRegistration
{
    /// <summary>
    /// The built-in agent (ADR 0007). Needs AddVetoable&lt;TContext&gt;() and an IChatClient in DI; tools are made per run for
    /// the run's principal, so one registration serves every user and agent.
    /// </summary>
    public static IServiceCollection AddVetoableAgent(this IServiceCollection services, Action<AgentChatOptions>? configure = null)
    {
        var options = new AgentChatOptions();
        configure?.Invoke(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IAgentConversationStore, InMemoryAgentConversationStore>();
        services.TryAddSingleton<AgentChat>();
        services.TryAddSingleton<IVetoableChatLimiter, NoChatLimits>();
        services.TryAddSingleton<AgentResumer>();
        services.AddSingleton<IVetoableEventHandler>(sp => sp.GetRequiredService<AgentResumer>());
        services.TryAddSingleton(new VetoableToolOptions());
        services.TryAddSingleton<VetoableToolset>();
        services.TryAddSingleton(sp => new AgentProposals(sp, sp.GetService<TimeProvider>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<AgentProposals>>()));
        // The limits of questions are AgentChatOptions.Questions and nothing else: no registration of their own to replace.
        services.TryAddSingleton(sp => new QuestionGate(sp.GetRequiredService<AgentChatOptions>().Questions, sp.GetService<TimeProvider>()));
        services.TryAddSingleton(sp => new ExplainAgent(sp.GetRequiredService<IChatClient>(), sp.GetRequiredService<VetoableToolset>(), sp.GetRequiredService<SemanticModel>(),
            sp.GetRequiredService<AgentChatOptions>().Questions, sp.GetService<TimeProvider>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<ExplainAgent>>()));
        services.TryAddSingleton(sp => new VetoableAgent(sp.GetRequiredService<IChatClient>(), sp.GetRequiredService<VetoableToolset>(),
            sp.GetService<TimeProvider>(), sp.GetRequiredService<AgentProposals>(), sp.GetServices<IAgentInstructionsContributor>()));
        return services;
    }

    /// <summary>
    /// T5.7: a domain event the app enqueues as <c>outbox.Enqueue("trigger:{name}", description, payloadJson)</c> starts an agent
    /// run; <paramref name="map"/> turns the payload into who runs and the first message (ADR 0008 §4).
    /// </summary>
    public static IServiceCollection AddVetoableAgentTrigger(this IServiceCollection services, string name, Func<System.Text.Json.JsonElement, AgentTriggerRun> map) =>
        services.AddSingleton<IVetoableEffectHandler>(sp => new AgentTrigger(name, map, sp));
}
