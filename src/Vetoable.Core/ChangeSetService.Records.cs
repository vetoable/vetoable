namespace Vetoable;

/// <summary>The writes that record what already happened on a failure path: a failed attempt, a terminal state.</summary>
public sealed partial class ChangeSetService
{
    /// <summary>
    /// A write that records what already happened (an attempt that failed, a terminal state): it must not be what fails. A
    /// transient failure of the write itself (a deadlock, a timeout) is tried again a few times with a short random wait. If it
    /// still cannot be written, nothing was (the store writes a suggestion and its entry together or not at all): the suggestion
    /// is as it was, and the caller is told it is busy, in plain words, never by the database's own exception.
    /// </summary>
    private async Task WriteRecordAsync(ChangeSet next, long expectedVersion, string evt, Principal actor, string payloadJson, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { await Write(next, expectedVersion, evt, actor, payloadJson, ct); return; }
            catch (Exception ex) when (ex is not VetoableException && TransientFailures.IsTransient(ex))
            {
                if (attempt >= RecordAttempts) throw new VetoableTransientException($"{next.Id} is busy: nothing was changed. Try again in a moment.", ex);
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(15, 60) * attempt), ct);
            }
        }
    }

    /// <summary>How often such a write is tried before the caller is told the suggestion is busy.</summary>
    public const int RecordAttempts = 4;
}
