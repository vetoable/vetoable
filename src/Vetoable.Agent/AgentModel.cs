using Microsoft.Extensions.AI;

namespace Vetoable.Agent;

/// <summary>What one run may use (ADR 0007 §2). Checked before every model call and every tool call.</summary>
public sealed record AgentLimits
{
    public int MaxModelCalls { get; init; } = 12;
    public int MaxToolCalls { get; init; } = 40;
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>Input + output tokens, as the chat client reports them.</summary>
    public long MaxTokens { get; init; } = 400_000;
    /// <summary>Money, from the token prices below; 0 prices: not counted.</summary>
    public decimal MaxCost { get; init; } = 2m;
    public decimal InputPricePerMillionTokens { get; init; }
    public decimal OutputPricePerMillionTokens { get; init; }

    /// <summary>A tool result longer than this enters the history capped, with a note to ask narrower (ADR 0020 §1).</summary>
    public int MaxToolResultChars { get; init; } = 16_000;

    /// <summary>The model sees at most this many of the newest messages; a call and its results stay together (ADR 0020 §2).</summary>
    public int MaxHistoryMessages { get; init; } = 80;

    /// <summary>Proposals one run may make (ADR 0020 §3).</summary>
    public int MaxProposalsPerRun { get; init; } = 5;

    /// <summary>
    /// Proposals one agent may make in <see cref="ProposalWindow"/>, across its runs (ADR 0020 §3). Counted in memory, per
    /// process: it starts again on restart (counting from the change store is v0.2).
    /// </summary>
    public int MaxProposalsPerAgent { get; init; } = 20;

    public TimeSpan ProposalWindow { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// An identical proposal within this time of its pending twin's creation (or in the same run) is an instant repeat and
    /// is merged into it; later, it is a new card that warns about the twin (ADR 0020 §4).
    /// </summary>
    public TimeSpan DuplicateWindow { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The most characters of added instructions, over all contributors (ADR 0026 point 2): about 3,000 tokens. The host can lower it; a
    /// part that does not fit is dropped whole and the drop is recorded in the run.
    /// </summary>
    public int MaxInstructionChars { get; init; } = 12_000;

    /// <summary>How long one contributor may take; later it gives no parts and the run records "unavailable" (ADR 0026 point 2).</summary>
    public TimeSpan ContributorTimeout { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>One run: this principal (a user via an agent, or an agent alone) continues this conversation.</summary>
public sealed record AgentRunRequest(Principal Principal, IList<ChatMessage> Conversation)
{
    public AgentLimits Limits { get; init; } = new();
    /// <summary>The host's instructions, added after Vetoable's own (which say that tool results are data).</summary>
    public string? Instructions { get; init; }
    /// <summary>Agent (a user or the host asked) or Event (a trigger started the run, ADR 0008 §4).</summary>
    public InitiatorKind Initiator { get; init; } = InitiatorKind.Agent;
    /// <summary>Called as soon as a tool call proposed a ChangeSet, before any step is yielded (a reader may stop at any step).</summary>
    public Func<Guid, Task>? OnProposed { get; init; }
    /// <summary>A rehearsal: every suggestion of this run is marked Trial (ADR 0026 point 5). Set by the server, never by the model or a tool argument.</summary>
    public bool IsTrial { get; init; }
    /// <summary>Names this run in what it proposes (<see cref="ChangeSetOrigin.RunId"/>); the chat gives its conversation's id.</summary>
    public string? RunId { get; init; }
}

public enum AgentStepKind { Text, ToolCall, ToolResult, Proposed, Question, Finished, Stopped,
    /// <summary>First step of a run that had contributors: Json says what instructions it used, dropped, or could not get (ADR 0026 point 3).</summary>
    Instructions }

/// <summary>
/// A step of a run, for a UI or a log. Tool results are exactly what the model saw (AgentView), never more (ADR 0007 §3).
/// </summary>
public sealed record AgentStep(AgentStepKind Kind)
{
    public string? Text { get; init; }
    public string? Tool { get; init; }
    public string? Json { get; init; }
    public Guid? ChangeSetId { get; init; }
    /// <summary>On a ToolResult the model got capped (ADR 0020 §1): the full result, kept for the run record; Json is what the model got.</summary>
    public string? FullJson { get; init; }
    /// <summary>On Finished, Question and Stopped: what the run used.</summary>
    public AgentUsage? Usage { get; init; }
}

public sealed record AgentUsage(int ModelCalls, int ToolCalls, long Tokens, decimal Cost, TimeSpan Elapsed);

public static class AgentStopReasons
{
    public const string Cancelled = "cancelled";
    public const string ModelCalls = "model call limit";
    public const string ToolCalls = "tool call limit";
    public const string Time = "time limit";
    public const string Tokens = "token limit";
    public const string Cost = "cost limit";
    public const string ModelFailed = "the model call failed";
}
