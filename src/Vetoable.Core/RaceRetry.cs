namespace Vetoable;

/// <summary>
/// A write that lost a race to another transaction (ADR 0023): tried again at once in a fresh attempt, up to
/// <see cref="Attempts"/> times; the last attempt's error is the caller's.
/// </summary>
internal static class RaceRetry
{
    public const int Attempts = 4;

    public static async Task<T> RunAsync<T>(Func<Task<T>> once, Func<Exception, bool> lostRace, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await once(); }
            catch (Exception ex) when (attempt < Attempts && lostRace(ex)) { await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), ct); }
        }
    }
}
