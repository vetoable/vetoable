namespace Vetoable;

/// <summary>A read the explain mode made (ADR 0023): which tool, on what, which rows and fields - never the values.</summary>
public sealed record QuestionStep(string Tool, string? Entity, IReadOnlyList<string> Keys, IReadOnlyList<string> Fields);

/// <summary>What an answer used, for who else may see it (ADR 0023 §3): an entity, the fields read in the clear, the rows.</summary>
public sealed record QuestionRead(string Entity, IReadOnlyList<string> Fields, IReadOnlyList<string> Keys);

/// <summary>A fact chip from a read: "query CatalogItem #99 · AvailableStock 100", the value as the asker read it.</summary>
public sealed record QuestionFact(string Tool, string? Entity, string? Key, string? Field, string? Value);

/// <summary>One question about a change set and, once there, its answer (ADR 0023, one row per turn).</summary>
public sealed record Question
{
    /// <summary>Made by the client: the same id again is the same turn.</summary>
    public required Guid Id { get; init; }
    public required Guid ChangeSetId { get; init; }
    /// <summary>Its place among the change set's questions, from 1: given by the store.</summary>
    public int Seq { get; init; }
    /// <summary>The person who asked (never an agent).</summary>
    public required string AskedBy { get; init; }
    public required DateTimeOffset AskedAtUtc { get; init; }
    public required ChangeSetStatus StatusAtAsk { get; init; }
    public required string Text { get; init; }
    public string? AnswerText { get; init; }
    /// <summary>
    /// The model's own words, before the scrub of internal identifiers (ADR 0023, rehearsal 2): kept for auditors and admins,
    /// so what the people read can be checked against what the model said. null when there is no answer.
    /// </summary>
    public string? AnswerModelText { get; init; }
    /// <summary>Why there is no answer ("The assistant could not answer."): the turn is failed, not interrupted.</summary>
    public string? AnswerError { get; init; }
    public string? Model { get; init; }
    public IReadOnlyList<QuestionStep> Steps { get; init; } = [];
    public IReadOnlyList<QuestionRead> Reads { get; init; } = [];
    public IReadOnlyList<QuestionFact> Facts { get; init; } = [];

    public bool Answered => AnswerText is not null || AnswerError is not null;
}

/// <summary>Where questions live (ADR 0023): the Entity Framework store and the memory one pass one contract suite.</summary>
public interface IQuestionStore
{
    /// <summary>
    /// Stores the question with the next Seq of its change set and, in the same transaction, appends <paramref name="asked"/> to
    /// the change set's audit chain: both or neither. The same <see cref="Question.Id"/> again writes nothing and returns the
    /// stored one (Inserted false). Never changes the change set itself.
    /// </summary>
    Task<(Question Question, bool Inserted)> AskAsync(Question question, AuditDraft asked, CancellationToken ct);

    /// <summary>
    /// Saves the answer (or why there is none) of a stored question and, in the same transaction, appends
    /// <paramref name="audit"/> (Answered) to the change set's chain; false, and nothing written, when it has one already.
    /// </summary>
    Task<bool> AnswerAsync(Question answered, AuditDraft audit, CancellationToken ct);

    Task<Question?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>The change set's questions after <paramref name="afterSeq"/>, oldest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<Question>> ListAsync(Guid changeSetId, int afterSeq, int limit, CancellationToken ct);

    /// <summary>How many questions each person asked about these change sets: the card's counts in one read.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> CountsAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct);
}

/// <summary>The audit event a question writes (ADR 0023): its payload is {"questionId": ...}, never the text.</summary>
public static class QuestionAudit
{
    public const string Asked = "Asked", Answered = "Answered";

    /// <summary>A question's entry: in the chain, but it moves no version of the change set.</summary>
    public static bool IsQuestion(string auditEvent) => auditEvent is Asked or Answered;

}
