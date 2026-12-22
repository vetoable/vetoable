namespace Vetoable.Core.Tests;

public class FingerprintTests
{
    private static Diff One(string field, string? before, string? after, string payload = "{}") =>
        new([new EntityChange("E", "1", ChangeKind.Modified, [new FieldChange(field, before, after)])], [new PlannedEffect("email", "d", payload)]);

    [Fact]
    public void Separators_inside_values_cannot_collide_B17() =>
        Assert.NotEqual(DiffFingerprint.Compute(One("f", "a|b", "c")), DiffFingerprint.Compute(One("f", "a", "b|c")));

    [Fact]
    public void Null_is_not_the_same_as_any_text() =>
        Assert.NotEqual(DiffFingerprint.Compute(One("f", null, "x")), DiffFingerprint.Compute(One("f", "∅", "x")));

    [Fact]
    public void Effect_payload_is_part_of_what_was_approved_B20() =>
        Assert.NotEqual(DiffFingerprint.Compute(One("f", "a", "b", """{"to":"a@x"}""")), DiffFingerprint.Compute(One("f", "a", "b", """{"to":"evil@x"}""")));

    [Fact]
    public void Replay_tape_is_not_fingerprinted() =>
        Assert.Equal(DiffFingerprint.Compute(One("f", "a", "b")), DiffFingerprint.Compute(One("f", "a", "b") with { Replay = ["t:x"] }));

    [Fact]
    public async Task Audit_time_is_kept_in_microseconds_so_every_database_round_trips_it_B32()
    {
        var h = new Harness();
        h.Clock.UtcNow = h.Clock.UtcNow.AddTicks(7);
        await h.Service.ProposeAsync(h.Domain.Refund(1, 1m), Harness.Agent, InitiatorKind.Agent);
        Assert.All(await h.Store.GetAuditAsync(default), a => Assert.Equal(0, a.AtUtc.Ticks % 10));
    }
}
