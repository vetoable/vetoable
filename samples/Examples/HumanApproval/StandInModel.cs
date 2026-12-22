using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

/// <summary>
/// Stands in for a model so the example runs without an API key: it understands "add N to product P" and calls the tool
/// Vetoable made from StockService.Add. Register any real IChatClient instead; nothing else changes.
/// </summary>
public sealed class StandInModel : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var last = messages.Last();
        if (last.Role == ChatRole.Tool)   // the tool answered: a suggestion that waits, or a refusal in your app's words
            return Say(last.Contents.OfType<FunctionResultContent>().Any(r => $"{r.Result}".Contains("\"error\""))
                ? "The app refused that, so I suggested nothing."
                : "I suggested it. A person has to approve it before anything changes.");
        var ask = Regex.Match(last.Text, @"add (\d+) to product (\d+)", RegexOptions.IgnoreCase);
        if (!ask.Success) return Say("Try: add 20 to product 1");
        var arguments = new Dictionary<string, object?> { ["productId"] = int.Parse(ask.Groups[2].Value), ["quantity"] = int.Parse(ask.Groups[1].Value) };
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-1", "stock_add", arguments)])));
    }

    private static Task<ChatResponse> Say(string text) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
