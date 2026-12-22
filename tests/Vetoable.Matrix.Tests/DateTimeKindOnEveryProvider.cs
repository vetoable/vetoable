using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.Matrix.Tests;

/// <summary>A row with times in every column a provider has for them.</summary>
public sealed class Moment
{
    public int Id { get; set; }
    /// <summary>The provider's own column for a DateTime: text on SQLite, datetime2 on SQL Server, timestamp with time zone on PostgreSQL.</summary>
    public DateTime? At { get; set; }
    /// <summary>A column without a zone on PostgreSQL (timestamp without time zone); as <see cref="At"/> elsewhere.</summary>
    public DateTime? Plain { get; set; }
    /// <summary>A column that keeps less than .NET writes: SQL Server's datetime (about 3 ms), PostgreSQL's timestamp(0), whole seconds.</summary>
    public DateTime? Coarse { get; set; }
    /// <summary>Text on SQLite, datetimeoffset on SQL Server, timestamp with time zone on PostgreSQL.</summary>
    public DateTimeOffset? AtOffset { get; set; }
}

public sealed class MomentsDb(DbContextOptions<MomentsDb> o) : DbContext(o)
{
    public DbSet<Moment> Moments => Set<Moment>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Moment>().Property(m => m.Id).ValueGeneratedNever();
        if (Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            b.Entity<Moment>().Property(m => m.Plain).HasColumnType("timestamp without time zone");
            b.Entity<Moment>().Property(m => m.Coarse).HasColumnType("timestamp(0) without time zone");
        }
        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer") b.Entity<Moment>().Property(m => m.Coarse).HasColumnType("datetime");
    }
}

public sealed class MomentActions(MomentsDb db)
{
    private static void Set(Moment m, string column, DateTime value)
    {
        if (column == "At") m.At = value; else if (column == "Plain") m.Plain = value; else m.Coarse = value;
    }

    /// <summary>A new row with a time of the given kind: what an app does with DateTime.UtcNow or DateTime.Now.</summary>
    [AgentAction("moments.add")]
    public async Task Add(int id, string column, long ticks, DateTimeKind kind, CancellationToken ct)
    {
        var m = new Moment { Id = id };
        Set(m, column, new DateTime(ticks, kind));
        db.Moments.Add(m);
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("moments.move")]
    public async Task Move(int id, string column, long ticks, DateTimeKind kind, CancellationToken ct)
    {
        Set(await db.Moments.SingleAsync(m => m.Id == id, ct), column, new DateTime(ticks, kind));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("moments.add_offset")]
    public async Task AddOffset(int id, long ticks, int offsetMinutes, CancellationToken ct)
    {
        db.Moments.Add(new Moment { Id = id, AtOffset = new DateTimeOffset(ticks, TimeSpan.FromMinutes(offsetMinutes)) });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("moments.move_offset")]
    public async Task MoveOffset(int id, long ticks, int offsetMinutes, CancellationToken ct)
    {
        (await db.Moments.SingleAsync(m => m.Id == id, ct)).AtOffset = new DateTimeOffset(ticks, TimeSpan.FromMinutes(offsetMinutes));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// A DateTime of any kind (DateTime.UtcNow, DateTime.Now, a value read from the database) and a DateTimeOffset with an offset are
/// suggestions like any other on every provider: shown as the database keeps them, applied, not stale while the data stands still,
/// stale when it moved, verified against the audit log, and taken back.
/// </summary>
[Collection("db")]
public class DateTimeKindOnEveryProvider(Databases dbs)
{
    private static readonly Principal Priya = Principal.Human("priya"), Marcus = Principal.Human("marcus");
    private static readonly long First = new DateTime(2026, 1, 2, 3, 4, 5, 123).Ticks, Second = new DateTime(2026, 6, 7, 8, 9, 10, 456).Ticks;

    private MatrixApp<MomentsDb> Start(Provider p) =>
        new(dbs.Fresh(p), v => v.AddActions<MomentActions>(), s => s.AddScoped<MomentActions>());

    public static TheoryData<Provider, DateTimeKind> Kinds()
    {
        var data = new TheoryData<Provider, DateTimeKind>();
        foreach (var p in Databases.Providers)
            foreach (var k in new[] { DateTimeKind.Utc, DateTimeKind.Local, DateTimeKind.Unspecified })
                data.Add(p, k);
        return data;
    }

    /// <summary>
    /// The column a kind can be written to. PostgreSQL's driver takes only Utc for timestamp with time zone and only Local or Unspecified
    /// for timestamp without time zone, and says so itself; SQLite and SQL Server take every kind in their one column.
    /// </summary>
    private static string ColumnFor(Provider p, DateTimeKind kind) => p == Provider.Postgres && kind != DateTimeKind.Utc ? "Plain" : "At";

    /// <summary>The text a time is shown and fingerprinted with: the clock time, and "Z" only where the column gives the kind back (PostgreSQL's timestamp with time zone).</summary>
    private static string Shown(Provider p, DateTimeKind kind, long ticks) =>
        new DateTime(ticks, p == Provider.Postgres && kind == DateTimeKind.Utc ? DateTimeKind.Utc : DateTimeKind.Unspecified).ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? Read(MomentsDb db, int id, string column) =>
        db.Moments.AsNoTracking().Where(m => m.Id == id).Select(m => column == "At" ? m.At : column == "Plain" ? m.Plain : m.Coarse).Single();

    private static async Task<ChangeSet> Applied(MatrixApp<MomentsDb> app, ChangeSet cs, Principal? approver = null)
    {
        var done = await app.Vetoable.ApproveAsync(cs.Id, approver ?? Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        // The record digest in the audit log is the stored diff's, at Proposed and at Applied (ADR 0029 §3).
        Assert.Empty(AuditVerifier.Verify(done, await app.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(done.Id, default)).Problems);
        return done;
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task A_DateTime_of_any_kind_is_suggested_shown_as_stored_applied_and_taken_back(Provider p, DateTimeKind kind)
    {
        await using var app = Start(p);
        var column = ColumnFor(p, kind);

        // A new row: suggested (it was refused as "does not fit its column" for Utc and Local wherever the column keeps no kind).
        var add = await app.Propose("moments.add", new { id = 1, column, ticks = First, kind });
        Assert.Equal(Shown(p, kind, First), add.Diff.Changes.Single().Fields.Single(f => f.Field == column).After);
        var added = await Applied(app, add);
        Assert.Equal(add.Fingerprint, added.Fingerprint);
        Assert.Equal(Shown(p, kind, First), added.AppliedDiff!.Changes.Single().Fields.Single(f => f.Field == column).After);
        Assert.Equal(First, app.Query(db => Read(db, 1, column))!.Value.Ticks); // the clock time as it was written

        // A change of the row: "before" is the text the first change showed, so the two cards read as one history.
        var move = await app.Propose("moments.move", new { id = 1, column, ticks = Second, kind });
        var field = move.Diff.Changes.Single().Fields.Single();
        Assert.Equal((column, Shown(p, kind, First), Shown(p, kind, Second)), (field.Field, field.Before, field.After));
        await Applied(app, move);
        Assert.Equal(Second, app.Query(db => Read(db, 1, column))!.Value.Ticks);

        // The same instant again is no change, whatever kind it is written with.
        var same = await Record.ExceptionAsync(() => app.Propose("moments.move", new { id = 1, column, ticks = Second, kind }));
        Assert.Contains("would change nothing", same?.Message);

        // Taken back: the row still holds what the change wrote, and gets back what it held before.
        await Applied(app, await app.Vetoable.ProposeRevertAsync(move.Id, Priya), Marcus);
        Assert.Equal(First, app.Query(db => Read(db, 1, column))!.Value.Ticks);
        await Applied(app, await app.Vetoable.ProposeRevertAsync(add.Id, Priya), Marcus);
        Assert.Equal(0, app.Query(db => db.Moments.Count()));
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task A_time_that_moved_since_the_suggestion_makes_it_stale_and_one_that_did_not_does_not(Provider p, DateTimeKind kind)
    {
        await using var app = Start(p);
        var column = ColumnFor(p, kind);
        await Applied(app, await app.Propose("moments.add", new { id = 1, column, ticks = First, kind }));
        var move = await app.Propose("moments.move", new { id = 1, column, ticks = Second, kind });
        var other = await app.Propose("moments.move", new { id = 1, column, ticks = Second + TimeSpan.TicksPerHour, kind });
        await Applied(app, move); // the data stood still between the dry run and the apply: not stale
        var late = await app.Vetoable.ApproveAsync(other.Id, Priya); // its "before" is no longer what the row holds
        Assert.Equal(ChangeSetStatus.Stale, late.Status);
        Assert.Equal(Second, app.Query(db => Read(db, 1, column))!.Value.Ticks);
    }

    [Theory, MemberData(nameof(Kinds))]
    public async Task A_time_finer_than_the_column_keeps_is_shown_as_stored_whatever_its_kind(Provider p, DateTimeKind kind)
    {
        // SQL Server's datetime keeps about 3 ms, PostgreSQL's timestamp(0) whole seconds; SQLite keeps every tick. The kind and the
        // precision are lost together: people are shown what the database holds.
        if (p == Provider.Postgres && kind == DateTimeKind.Utc) return; // the driver writes Utc only to timestamp with time zone
        await using var app = Start(p);
        var ticks = new DateTime(2026, 1, 2, 3, 4, 5).Ticks + 1_234_567; // .1234567 s
        var add = await app.Propose("moments.add", new { id = 1, column = "Coarse", ticks, kind });
        var shown = add.Diff.Changes.Single().Fields.Single(f => f.Field == "Coarse").After!;
        await Applied(app, add);
        var kept = app.Query(db => Read(db, 1, "Coarse"))!.Value;
        Assert.Equal(DateTime.SpecifyKind(kept, DateTimeKind.Unspecified).ToString("O", CultureInfo.InvariantCulture), shown);
        if (p == Provider.Sqlite) Assert.Equal(ticks, kept.Ticks);
        else Assert.NotEqual(ticks, kept.Ticks);
        await Applied(app, await app.Vetoable.ProposeRevertAsync(add.Id, Priya), Marcus);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_DateTimeOffset_with_an_offset_keeps_its_instant_and_is_taken_back(Provider p)
    {
        await using var app = Start(p);
        var add = await app.Propose("moments.add_offset", new { id = 1, ticks = First, offsetMinutes = p == Provider.Postgres ? 0 : 120 });
        // PostgreSQL's timestamp with time zone holds an instant and no offset, and its driver takes only offset zero (below).
        var offset = p == Provider.Postgres ? "+00:00" : "+02:00";
        Assert.Equal($"2026-01-02T03:04:05.1230000{offset}", add.Diff.Changes.Single().Fields.Single(f => f.Field == "AtOffset").After);
        await Applied(app, add);
        var move = await app.Propose("moments.move_offset", new { id = 1, ticks = Second, offsetMinutes = p == Provider.Postgres ? 0 : -330 });
        var field = move.Diff.Changes.Single().Fields.Single();
        Assert.Equal(($"2026-01-02T03:04:05.1230000{offset}", $"2026-06-07T08:09:10.4560000{(p == Provider.Postgres ? "+00:00" : "-05:30")}"), (field.Before, field.After));
        await Applied(app, move);
        var kept = app.Query(db => db.Moments.Single().AtOffset)!.Value;
        Assert.Equal((Second, p == Provider.Postgres ? TimeSpan.Zero : TimeSpan.FromMinutes(-330)), (kept.Ticks, kept.Offset));

        // The same instant said with another offset: SQLite and SQL Server keep the offset, so it is a change of the stored value.
        if (p != Provider.Postgres)
        {
            var sameInstant = await app.Propose("moments.move_offset", new { id = 1, ticks = Second + 330 * TimeSpan.TicksPerMinute, offsetMinutes = 0 });
            Assert.Equal("2026-06-07T13:39:10.4560000+00:00", sameInstant.Diff.Changes.Single().Fields.Single().After);
        }
        await Applied(app, await app.Vetoable.ProposeRevertAsync(move.Id, Priya), Marcus);
        var back = app.Query(db => db.Moments.Single().AtOffset)!.Value;
        Assert.Equal((First, p == Provider.Postgres ? TimeSpan.Zero : TimeSpan.FromHours(2)), (back.Ticks, back.Offset));
    }

    [Fact]
    public async Task What_PostgreSQL_s_driver_does_not_write_is_refused_in_its_own_words_and_nothing_is_stored()
    {
        // Not Vetoable's rule: Npgsql writes only Utc to timestamp with time zone, only offset zero for a DateTimeOffset, and never
        // Utc to timestamp without time zone. The app would get the same error without Vetoable; a suggestion is not made.
        await using var app = Start(Provider.Postgres);
        Assert.NotNull(await Record.ExceptionAsync(() => app.Propose("moments.add", new { id = 1, column = "At", ticks = First, kind = DateTimeKind.Local })));
        Assert.NotNull(await Record.ExceptionAsync(() => app.Propose("moments.add", new { id = 1, column = "Plain", ticks = First, kind = DateTimeKind.Utc })));
        Assert.NotNull(await Record.ExceptionAsync(() => app.Propose("moments.add_offset", new { id = 1, ticks = First, offsetMinutes = 120 })));
        Assert.Equal(0, app.Query(db => db.Moments.Count()));
        Assert.Empty(await app.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default));
    }
}
