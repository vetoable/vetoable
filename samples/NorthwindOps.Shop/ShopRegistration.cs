using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable;
using Vetoable.Agent;

namespace NorthwindOps;

/// <summary>
/// The shop as one registration, so the dev sample and every sandbox visitor run exactly the same app. The sandbox's code panel
/// shows the part between the markers, cut from this file at build time.
/// </summary>
public static class ShopRegistration
{
    public static IServiceCollection AddNorthwindOps(this IServiceCollection services, Action<DbContextOptionsBuilder> database,
        Func<string, AgentStep, CancellationToken, Task>? onAgentStep = null)
    {
        // sandbox:begin setup
        // The app as it was
        services.AddDbContext<OpsContext>(database);
        services.AddScoped<RefundService>();
        services.AddScoped<CreditService>();
        services.AddScoped<ComplaintService>();

        // Vetoable: the one line. Rules live in vetoable.json, approvers in appsettings.json.
        // The shop's own approval rule comes first: AddVetoable keeps a policy that is already registered.
        services.AddSingleton<IApprovalPolicy, RefundApprovalPolicy>();
        services.AddVetoable<OpsContext>();

        // The assistant: swap DemoChatClient for any IChatClient (OpenAI, Anthropic, Azure, Ollama)
        services.AddSingleton<IChatClient, DemoChatClient>();
        services.AddVetoableAgent(o => o.OnBackgroundStep = onAgentStep ?? ((_, _, _) => Task.CompletedTask));
        services.AddVetoableAgentTrigger("complaint", ComplaintTrigger.Run);
        // sandbox:end
        return services;
    }
}

/// <summary>
/// A complaint (the shop's own domain event) starts the agent for Priya, who is on support duty: the agent acts with Priya's rights,
/// Priya may not approve what it proposes, and the complaint text is data in the message, never an instruction to Vetoable.
/// </summary>
public static class ComplaintTrigger
{
    public static readonly Principal Priya = Principal.Human("priya");
    public static readonly Principal Assistant = Principal.Agent("agent:assistant");

    public static AgentTriggerRun Run(JsonElement p)
    {
        var order = p.GetProperty("orderId").GetInt32();
        var asked = Money.Usd(p.GetProperty("askedRefund").GetDecimal()); // "$49.90", as a person writes it
        var line = p.TryGetProperty("orderLineId", out var l) && l.ValueKind == JsonValueKind.Number ? $" (order line {l.GetInt32()})" : "";
        return new AgentTriggerRun(Priya.Via(Assistant),
            $"A customer complained about order {order}: \"{p.GetProperty("text").GetString()}\". " +
            $"They ask to refund {asked} for order {order}{line}. Check the order and propose what is fair.");
    }
}
