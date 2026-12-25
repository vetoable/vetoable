namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// ADR 0028 §3: a stamped time must be the time of the change. How near is near, for a time with an offset, a time without one
/// (read as UTC and in the app's own zone), and a date without a time; and what people are told when a stamp is something else.
/// </summary>
public class StampedClockTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo TenAhead = TimeZoneInfo.CreateCustomTimeZone("ten-ahead", TimeSpan.FromHours(10), "ten-ahead", "ten-ahead");

    private static Func<string, bool> Time(DateTimeOffset now, TimeZoneInfo zone, params DateTimeOffset[] recorded)
    {
        var run = new StampedColumns.Context(now, recorded, new HashSet<string>(), zone);
        return text => StampedColumns.None.Verify("Ledger", "1", "CreatedAt", StampKind.Time, null, text, run) is null;
    }

    [Fact]
    public void A_time_with_an_offset_is_the_instant_it_names_and_may_be_ten_minutes_from_the_clock()
    {
        var ok = Time(Noon, TimeZoneInfo.Utc);
        Assert.True(ok("2026-03-10T12:00:00.0000000+00:00"));
        Assert.True(ok("2026-03-10T14:05:00.0000000+02:00"));   // 12:05 UTC
        Assert.False(ok("2026-03-10T12:05:00.0000000+02:00"));  // 10:05 UTC: the clock time fits, the instant does not
        Assert.True(ok("2026-03-10T12:10:00.0000000Z"));        // the window's edge, either side
        Assert.True(ok("2026-03-10T11:50:00.0000000Z"));
        Assert.False(ok("2026-03-10T12:10:00.0000001Z"));
        Assert.False(ok("2026-03-10T11:49:59.9999999Z"));
        Assert.False(ok("yesterday"));
    }

    [Fact]
    public void A_time_the_action_took_from_the_recorded_clock_passes_days_later_to_the_hundredth_of_a_second()
    {
        var taken = Noon.AddDays(-3);
        var ok = Time(Noon, TimeZoneInfo.Utc, taken);
        Assert.True(ok(taken.ToString("O")));
        Assert.True(ok(taken.AddMilliseconds(10).ToString("O")));
        Assert.True(ok(taken.AddMilliseconds(-10).ToString("O")));
        Assert.False(ok(taken.AddMilliseconds(10).AddTicks(1).ToString("O")));
        Assert.False(ok(taken.AddMilliseconds(-10).AddTicks(-1).ToString("O")));
    }

    [Fact]
    public void A_time_without_an_offset_is_read_as_UTC_and_in_the_apps_own_zone()
    {
        var ok = Time(Noon, TenAhead);
        Assert.True(ok("2026-03-10T12:03:00.0000000"));   // DateTime.UtcNow read back from a column without an offset
        Assert.True(ok("2026-03-10T22:03:00.0000000"));   // DateTime.Now in the app's zone, ten hours ahead
        Assert.False(ok("2026-03-10T17:00:00.0000000"));  // neither
        Assert.False(ok("2026-03-10T02:03:00.0000000"));  // ten hours the other way
    }

    [Fact]
    public void A_time_that_does_not_exist_in_the_apps_zone_is_refused_not_an_error()
    {
        // Clocks in New York went from 02:00 to 03:00 on 8 March 2026: 02:30 was never on a wall there.
        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var ok = Time(new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero), newYork);
        Assert.False(ok("2026-03-08T02:30:00.0000000"));
        Assert.True(ok("2026-03-08T03:30:00.0000000"));   // 07:30 UTC, in daylight time
    }

    [Fact]
    public void A_date_without_a_time_may_be_a_day_from_today_in_UTC_or_in_the_apps_zone()
    {
        var utc = Time(Noon, TimeZoneInfo.Utc);
        Assert.True(utc("2026-03-10"));
        Assert.True(utc("2026-03-09"));
        Assert.True(utc("2026-03-11"));
        Assert.False(utc("2026-03-12"));
        Assert.False(utc("2026-03-08"));

        // 23:30 UTC on the 10th is already the 11th ten hours ahead: the app's own "today" counts too.
        var late = Time(new DateTimeOffset(2026, 3, 10, 23, 30, 0, TimeSpan.Zero), TenAhead);
        Assert.True(late("2026-03-12"));    // a day after the app's today
        Assert.True(late("2026-03-09"));    // a day before today in UTC
        Assert.False(late("2026-03-13"));
        Assert.False(late("2026-03-08"));
    }

    [Fact]
    public void People_are_told_which_field_of_which_row_and_what_a_stamp_of_that_kind_must_be()
    {
        var stamped = StampedColumns.None;
        var run = new StampedColumns.Context(Noon, [], new HashSet<string> { "jordan" }, TimeZoneInfo.Utc);
        Assert.Equal("Ledger 7 CreatedAt is stamped as a time, but was set to a time far from the clock. A stamped time is the time of the change.",
            stamped.Verify("Ledger", "7", "CreatedAt", StampKind.Time, null, "2020-01-01T00:00:00.0000000Z", run));
        Assert.Equal("Ledger 7 LastModifiedBy is stamped as a person, but was set to someone who is not part of this change (its author, an approver or the one who applied it).",
            stamped.Verify("Ledger", "7", "LastModifiedBy", StampKind.Person, "jordan", "mallory", run));
        Assert.Equal("Ledger 7 Version is stamped as a token, but was set to something that is not a token (a Guid, a number or bytes).",
            stamped.Verify("Ledger", "7", "Version", StampKind.Token, null, "drop table", run));
        // A value that did not change, was cleared, or is only blank is not a stamp to check.
        Assert.Null(stamped.Verify("Ledger", "7", "LastModifiedBy", StampKind.Person, "mallory", "mallory", run));
        Assert.Null(stamped.Verify("Ledger", "7", "LastModifiedBy", StampKind.Person, "mallory", null, run));
        Assert.Null(stamped.Verify("Ledger", "7", "LastModifiedBy", StampKind.Person, "mallory", " ", run));
    }
}
