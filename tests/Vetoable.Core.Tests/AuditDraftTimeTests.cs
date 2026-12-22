namespace Vetoable.Core.Tests;

// The audit chain hashes AtUtc and reads it back from the store; PostgreSQL keeps whole microseconds, so every way of
// setting the time must round to them, or the chain reads as tampered.
public class AuditDraftTimeTests
{
    static readonly DateTimeOffset Fine = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero).AddTicks(1234567);

    [Fact]
    public void The_constructor_rounds_down_to_whole_microseconds()
    {
        var draft = new AuditDraft(Guid.NewGuid(), "Asked", "sam", Fine, "{}");
        Assert.Equal(Fine.AddTicks(-7), draft.AtUtc);
    }

    [Fact]
    public void A_with_expression_rounds_too()
    {
        var draft = new AuditDraft(Guid.NewGuid(), "Asked", "sam", DateTimeOffset.UnixEpoch, "{}") with { AtUtc = Fine };
        Assert.Equal(0, draft.AtUtc.Ticks % 10);
        Assert.Equal(Fine.AddTicks(-7), draft.AtUtc);
    }
}
