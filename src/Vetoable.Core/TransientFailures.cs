using System.Data.Common;

namespace Vetoable;

/// <summary>A failure that a later attempt can survive: the ChangeSet stays Approved and is retried (ADR 0004 §4, ADR 0005).</summary>
public sealed class VetoableTransientException(string message, Exception inner) : VetoableException(message)
{
    public Exception Failure { get; } = inner;
}

/// <summary>Transient database failures by provider code (ADR 0004 §4): deadlocks, serialization conflicts, timeouts, busy.</summary>
internal static class TransientFailures
{
    private static readonly HashSet<string> SqlStates = ["40001", "40P01"];   // PostgreSQL serialization failure, deadlock
    private const int SqlServerTimeout = -2;
    private static readonly HashSet<int> SqlServerNumbers = [1205, 3960, SqlServerTimeout];  // deadlock victim, snapshot conflict, timeout
    private static readonly HashSet<int> SqliteCodes = [5, 6];                // SQLITE_BUSY, SQLITE_LOCKED

    public static bool IsTransient(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException) return true;
            if (e is DbException { IsTransient: true } || Coded(e, withTimeout: true)) return true;
        }
        return false;
    }

    /// <summary>
    /// The database chose this transaction as the loser of a race (serialization failure, deadlock, snapshot conflict, busy):
    /// nothing went wrong with the work itself, so it is tried again at once rather than counted as a failed attempt.
    /// </summary>
    public static bool IsRaceLost(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (Coded(e, withTimeout: false)) return true; // the codes above, except a timeout
        return false;
    }

    /// <summary>One of the codes above (one list for both questions, so they cannot drift apart).</summary>
    private static bool Coded(Exception e, bool withTimeout) =>
        e is DbException db
        && (db.SqlState is { } state && SqlStates.Contains(state)
            || Number(db, "Number") is { } n && SqlServerNumbers.Contains(n) && (withTimeout || n != SqlServerTimeout)
            || Number(db, "SqliteErrorCode") is { } c && SqliteCodes.Contains(c));

    private static int? Number(DbException e, string property) =>
        e.GetType().GetProperty(property)?.GetValue(e) is int n ? n : null;
}
