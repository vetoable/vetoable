using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// A model for the staff chat's tests: "refund N on ORDER" reads the order, then proposes the refund; anything else is
/// answered in words. Counts its calls, so a repeated send that runs nothing is seen.
/// </summary>
public sealed class StaffModel : IChatClient
{
    public int Calls;
    public TimeSpan Delay { get; set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref Calls);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        var list = messages.ToList();
        var last = list[^1];
        var asked = list.Last(m => m.Role == ChatRole.User).Text;
        if (last.Role == ChatRole.User && asked.StartsWith("refund", StringComparison.OrdinalIgnoreCase))
            return Call("get", new { entity = "Order", key = "1048" });
        if (last.Role == ChatRole.Tool && list.Count(m => m.Role == ChatRole.Tool) % 2 == 1 && asked.StartsWith("refund", StringComparison.OrdinalIgnoreCase))
        {
            var amount = decimal.Parse(asked.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
            return Call("refunds_issue", new { orderId = 1048, amount, reason = "asked in the chat" });
        }
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, last.Role == ChatRole.Tool ? "I asked a manager to approve it." : "Hello! " + asked));
    }

    private static ChatResponse Call(string tool, object args) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), tool,
            JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value))]));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
