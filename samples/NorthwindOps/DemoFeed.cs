using System.Text.Json;
using Vetoable.Agent;

namespace NorthwindOps;

/// <summary>One line of the sandbox: what the customer did, what the agent did, which email went out.</summary>
public sealed record FeedItem(DateTimeOffset At, string Lane, string Text, Guid? ChangeSetId = null);

/// <summary>
/// DEMO ONLY: what happened outside Vetoable's own audit log (the complaint, the agent's steps, sent emails), for the sandbox
/// page. In memory: a restart starts the story again; the audit log in the database stays the record.
/// </summary>
public sealed class DemoFeed(TimeProvider clock)
{
    private readonly List<FeedItem> _items = new();

    public void Add(string lane, string text, Guid? changeSetId = null)
    {
        lock (_items) _items.Add(new FeedItem(clock.GetUtcNow(), lane, text, changeSetId));
    }

    public IReadOnlyList<FeedItem> Snapshot() { lock (_items) return _items.ToList(); }

    public int Count { get { lock (_items) return _items.Count; } }

    /// <summary>The agent's background steps, told in plain words (tool results are what the model saw; not shown).</summary>
    public Task OnAgentStep(string conversation, AgentStep step, CancellationToken ct)
    {
        switch (step.Kind)
        {
            case AgentStepKind.ToolCall:
                Add("agent", $"Calls {Readable.Tool(step.Tool)} {Readable.Args(step.Json)}");
                break;
            case AgentStepKind.Proposed:
                Add("agent", "Proposed a change. It waits for people to approve.", step.ChangeSetId);
                break;
            case AgentStepKind.Text when !string.IsNullOrWhiteSpace(step.Text):
                Add("agent", step.Text!);
                break;
            case AgentStepKind.Stopped:
                Add("agent", "Stopped: " + step.Text);
                break;
        }
        return Task.CompletedTask;
    }
}
