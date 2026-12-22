using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>A scripted model for the explain mode: each call gets what the model saw, answers by the script.</summary>
public sealed class ExplainModel : IChatClient
{
    public List<(List<ChatMessage> Messages, ChatOptions? Options)> Calls { get; } = [];
    public Func<List<ChatMessage>, ChatResponse> Script { get; set; } = _ => Say("Stock is what the data says.");
    public Action? During { get; set; }
    /// <summary>A model that takes this long and does not listen to cancellation (the explain mode must cut it itself).</summary>
    public TimeSpan Delay { get; set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var seen = messages.ToList();
        lock (Calls) Calls.Add((seen, options));
        During?.Invoke();
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, CancellationToken.None);
        return Script(seen);
    }

    public static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "scripted" };

    public static ChatResponse Call(string tool, object args) => new(new ChatMessage(ChatRole.Assistant,
        [new FunctionCallContent(Guid.NewGuid().ToString("N"), tool, JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value))]));

    /// <summary>Reads first (the calls), then says the text: one call per round.</summary>
    public static Func<List<ChatMessage>, ChatResponse> Reads(string answer, params (string Tool, object Args)[] calls) => seen =>
    {
        var done = seen.Count(m => m.Role == ChatRole.Tool);
        return done < calls.Length ? Call(calls[done].Tool, calls[done].Args) : Say(answer);
    };

    /// <summary>What the tool calls returned, as the model got them.</summary>
    public static IEnumerable<string> Results(List<ChatMessage> seen) =>
        seen.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => JsonSerializer.Serialize(r.Result));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

public static class QuestionKit
{
    public const string Q = "/vetoable/changesets";

    /// <summary>A shop whose explain mode answers by <paramref name="model"/>; Nora reads sensitive values, Marcus does not.</summary>
    public static WebShop Shop(ExplainModel model, AgentQuestionLimits? limits = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? more = null)
    {
        var shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:SensitiveReaders"] = "nora";
            b.Services.AddSingleton<IChatClient>(model);
            if (limits is not null) b.Services.AddSingleton(new AgentChatOptions { StaffAgentId = "agent:refunds", Questions = limits }); // the public way: the options of AddVetoableAgent
            more?.Invoke(b);
        });
        shop.Users.Roles["nora"] = ["manager"];
        return shop;
    }

    public static async Task<ChangeSet> Propose(WebShop shop, string reason = "damaged", Principal? by = null) =>
        await shop.Services.GetRequiredService<ChangeSetService>().ProposeAsync(
            shop.Services.GetRequiredService<ActionRegistry>().Call("refunds.issue", new { orderId = 1048, amount = 20m, reason }),
            by ?? Principal.Human("jordan"), by?.ActingAgent is null ? InitiatorKind.Human : InitiatorKind.Agent);

    public static Task<(int Status, JsonElement Body, string? ETag)> Ask(WebShop shop, string who, Guid change, string text, Guid? id = null) =>
        shop.Http(shop.Token(who)).Send(HttpMethod.Post, $"{Q}/{change}/questions", new { id = id ?? Guid.NewGuid(), text });

    public static async Task<JsonElement> Thread(WebShop shop, string who, Guid change) =>
        (await shop.Http(shop.Token(who)).Send(HttpMethod.Get, $"{Q}/{change}/questions")).Body.GetProperty("items");
}
