using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using NorthwindOps;

namespace NorthwindOps.Tests;

/// <summary>ADR 0013, product map §6: the fixture assistant's replies name no record or change by a GUID, whatever reaches it.</summary>
public sealed class NoIdsInRepliesTests
{
    private static readonly Regex Guid_ = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    private static async Task<string> Reply(params ChatMessage[] messages) => (await new DemoChatClient().GetResponseAsync(messages)).Text;

    [Theory]
    [InlineData("Applied")] [InlineData("Stale")] [InlineData("Rejected")] [InlineData("Failed")]
    [InlineData("Expired")] [InlineData("Withdrawn")] [InlineData("Approved")] [InlineData("Reverted")]
    public async Task A_notification_of_any_status_is_told_without_the_changes_id(string status)
    {
        var id = Guid.NewGuid();
        var reply = await Reply(new ChatMessage(ChatRole.User,
            $"[Vetoable notification, not a message from the user] The change {id} you proposed is now {status}: {{\"changeSetId\":\"{id}\"}}"));
        Assert.DoesNotMatch(Guid_, reply);
        Assert.NotEmpty(reply);
    }

    [Fact]
    public async Task A_refusal_that_quotes_an_id_is_told_without_it()
    {
        var id = Guid.NewGuid();
        var reply = await Reply(
            new ChatMessage(ChatRole.User, "refund 5 for order 10248"),
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "refunds_issue", new Dictionary<string, object?> { ["orderId"] = 10248, ["amount"] = 5 })]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", $"{{\"error\":\"ChangeSet {id} is Applied; 'approve' is not allowed.\"}}")]));
        Assert.Contains("I could not do that", reply);
        Assert.DoesNotMatch(Guid_, reply);
    }
}
