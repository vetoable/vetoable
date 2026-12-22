using System.Data.Common;

namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0004 §4, ADR 0023: which database failures a later attempt can survive (transient) and which mean only that this
/// transaction lost a race (tried again at once). The provider codes are read by name, as the real providers expose them.
/// </summary>
public class TransientFailureTests
{
    private sealed class PgError(string? state) : DbException("pg") { public override string? SqlState => state; }
    private sealed class SqlServerError(int number) : DbException("sql") { public int Number => number; }
    private sealed class SqliteError(int code) : DbException("sqlite") { public int SqliteErrorCode => code; }
    private sealed class FlaggedError(bool transient) : DbException("flag") { public override bool IsTransient => transient; }
    private sealed class TextNumber() : DbException("text") { public string Number => "1205"; }

    public static TheoryData<Exception, bool, bool> Failures => new()
    {
        { new PgError("40001"), true, true },   // serialization failure
        { new PgError("40P01"), true, true },   // deadlock
        { new PgError("23505"), false, false }, // unique violation: a real error
        { new PgError(null), false, false },
        { new SqlServerError(1205), true, true }, // deadlock victim
        { new SqlServerError(3960), true, true }, // snapshot conflict
        { new SqlServerError(-2), true, false },  // a timeout is worth another attempt, but it is not a lost race
        { new SqlServerError(2627), false, false },
        { new SqliteError(5), true, true },       // busy
        { new SqliteError(6), true, true },       // locked
        { new SqliteError(19), false, false },    // constraint
        { new FlaggedError(true), true, false },
        { new FlaggedError(false), false, false },
        { new TextNumber(), false, false },
        { new TimeoutException(), true, false },
        { new InvalidOperationException("x"), false, false },
    };

    [Theory, MemberData(nameof(Failures))]
    public void Each_failure_is_transient_or_a_lost_race_by_its_code(Exception failure, bool transient, bool raceLost)
    {
        Assert.Equal(transient, TransientFailures.IsTransient(failure));
        Assert.Equal(raceLost, TransientFailures.IsRaceLost(failure));
    }

    [Theory, MemberData(nameof(Failures))]
    public void A_wrapped_failure_counts_as_the_one_inside(Exception failure, bool transient, bool raceLost)
    {
        var wrapped = new InvalidOperationException("outer", new Exception("middle", failure));
        Assert.Equal(transient, TransientFailures.IsTransient(wrapped));
        Assert.Equal(raceLost, TransientFailures.IsRaceLost(wrapped));
    }
}
