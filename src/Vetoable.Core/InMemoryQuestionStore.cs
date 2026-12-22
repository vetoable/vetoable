namespace Vetoable;

/// <summary>
/// Questions in memory (tests, demos): each question and its Asked entry are written under the change set store's one lock,
/// so both or neither (ADR 0023).
/// </summary>
public sealed class InMemoryQuestionStore(InMemoryChangeSetStore changes) : IQuestionStore
{
    private readonly Dictionary<Guid, Question> _items = new();

    public Task<(Question Question, bool Inserted)> AskAsync(Question question, AuditDraft asked, CancellationToken ct) =>
        Task.FromResult(changes.Locked(() =>
        {
            if (_items.TryGetValue(question.Id, out var known)) return (known, false);
            var stored = question with { Seq = _items.Values.Count(q => q.ChangeSetId == question.ChangeSetId) + 1 };
            if (!changes.AppendLocked(asked)) throw new VetoableException("There is no such change.");
            _items[question.Id] = stored;
            return (stored, true);
        }));

    public Task<bool> AnswerAsync(Question answered, AuditDraft audit, CancellationToken ct) =>
        Task.FromResult(changes.Locked(() =>
        {
            if (!_items.TryGetValue(answered.Id, out var stored) || stored.Answered) return false;
            if (!changes.AppendLocked(audit)) return false;
            _items[answered.Id] = stored with
            {
                AnswerText = answered.AnswerText, AnswerModelText = answered.AnswerModelText, AnswerError = answered.AnswerError, Model = answered.Model,
                Steps = answered.Steps, Reads = answered.Reads, Facts = answered.Facts,
            };
            return true;
        }));

    public Task<Question?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(changes.Locked(() => _items.GetValueOrDefault(id)));

    public Task<IReadOnlyList<Question>> ListAsync(Guid changeSetId, int afterSeq, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Question>>(changes.Locked(() =>
            _items.Values.Where(q => q.ChangeSetId == changeSetId && q.Seq > afterSeq).OrderBy(q => q.Seq).Take(limit).ToList()));

    public Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> CountsAsync(IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>>(changes.Locked(() =>
            changeSetIds.Distinct().ToDictionary(id => id, id => (IReadOnlyDictionary<string, int>)_items.Values.Where(q => q.ChangeSetId == id)
                .GroupBy(q => q.AskedBy, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal))));
}
