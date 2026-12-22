namespace Vetoable.Core.Tests;

/// <summary>
/// ADR 0016 §19, ADR 0021 §4: what people read about a change the system decided. The sentences are product text, so they are
/// pinned word for word here; the codes are what the windows switch on.
/// </summary>
public class StatusReasonTextTests
{
    private static ChangeSet With(ChangeSetStatus status, string? reason) => new()
    {
        Id = Guid.NewGuid(), Version = 2, Status = status, Author = Principal.Human("sam"), Initiator = InitiatorKind.Human,
        Action = new ActionCall("a", "s", "{}"), Diff = Diff.Empty, Fingerprint = "f", RequiredApprovals = 1,
        CreatedAtUtc = DateTimeOffset.UnixEpoch, ExpiresAtUtc = DateTimeOffset.UnixEpoch, StatusReason = reason,
    };

    [Fact]
    public void The_sentences_people_read_are_exact()
    {
        Assert.Equal("The data changed while this waited, so nothing was applied. Ask for it again to apply it to the data as it is now.", StatusReasons.DataChanged);
        Assert.Equal("The app's code for this action changed while it waited, so nothing was applied. Ask for it again.", StatusReasons.CodeChanged);
        Assert.Equal("Nobody decided in time, so nothing was applied.", StatusReasons.Expired);
        Assert.Equal("The approval is too old to apply, so nothing was applied. Ask for it again.", StatusReasons.TooOld);
        Assert.Equal("The person who asked no longer has the right to, so nothing was applied.", StatusReasons.AuthorLostRight);
        Assert.Equal("priya, who approved it, no longer has the right to, so nothing was applied.", StatusReasons.ApproverLostRight("priya"));
        Assert.Equal("Gave up after 5 attempts. The database was busy.", StatusReasons.GaveUp(5, "The database was busy."));
    }

    public static TheoryData<ChangeSetStatus, string?, string?> Codes => new()
    {
        { ChangeSetStatus.Stale, StatusReasons.CodeChanged, "code-changed" },
        { ChangeSetStatus.Stale, StatusReasons.DataChanged, "data-changed" },
        { ChangeSetStatus.Stale, "anything else", "data-changed" },
        { ChangeSetStatus.Expired, StatusReasons.TooOld, "too-old" },
        { ChangeSetStatus.Expired, StatusReasons.Expired, "expired" },
        { ChangeSetStatus.Failed, StatusReasons.AuthorLostRight, "no-permission" },
        { ChangeSetStatus.Failed, StatusReasons.ApproverLostRight("priya"), "no-permission" },
        { ChangeSetStatus.Failed, StatusReasons.GaveUp(5, "busy"), "gave-up" },
        { ChangeSetStatus.Failed, "Order 7 is closed.", "refused" },
        { ChangeSetStatus.Reverted, "Taken back by x.", "taken-back" },
        { ChangeSetStatus.Applied, "In force again.", "in-force-again" },
        { ChangeSetStatus.Approved, "Could not be applied now.", "retrying" },
        { ChangeSetStatus.Rejected, "Not this week.", null },
        { ChangeSetStatus.Pending, "x", null },
        { ChangeSetStatus.Failed, null, null },
        { ChangeSetStatus.Failed, "", null },
    };

    [Theory, MemberData(nameof(Codes))]
    public void Each_decision_has_its_code_and_keeps_its_sentence(ChangeSetStatus status, string? reason, string? code)
    {
        var of = StatusReasons.Of(With(status, reason));
        Assert.Equal(code, of?.Code);
        if (code is not null) Assert.Equal(status == ChangeSetStatus.Stale && code == "data-changed" ? StatusReasons.DataChanged : reason, of!.Value.Text);
    }

    [Fact]
    public void A_reason_that_only_contains_the_lost_right_words_is_a_refusal()
    {
        Assert.Equal("refused", StatusReasons.Of(With(ChangeSetStatus.Failed, "x no longer has the right to, so nothing was applied. Later."))?.Code);
        Assert.Equal("refused", StatusReasons.Of(With(ChangeSetStatus.Failed, "It Gave up after 2 attempts."))?.Code);
    }

    private static EntityChange Row(string key, ChangeKind kind, params FieldChange[] fields) => new("Order", key, kind, fields);
    private static FieldChange F(string field, string? before, string? after) => new(field, before, after);
    private static Diff D(params EntityChange[] rows) => new(rows, []);

    [Fact]
    public void The_first_difference_names_what_moved_and_its_values()
    {
        var proposed = D(Row("7", ChangeKind.Modified, F("Status", "Open", "Closed"), F("Total", "10", "12")));
        Assert.Null(StatusReasons.FirstDifference(proposed, proposed));
        Assert.Equal(new DataDifference("gone", "Order", "7", false), StatusReasons.FirstDifference(proposed, D()));
        Assert.Equal(new DataDifference("field-gone", "Order", "7", false, "Total"),
            StatusReasons.FirstDifference(proposed, D(Row("7", ChangeKind.Modified, F("Status", "Open", "Closed")))));
        Assert.Equal(new DataDifference("was", "Order", "7", false, "Total", "10", "11"),
            StatusReasons.FirstDifference(proposed, D(Row("7", ChangeKind.Modified, F("Status", "Open", "Closed"), F("Total", "11", "12")))));
        Assert.Equal(new DataDifference("would-be", "Order", "7", false, "Status", "Closed", "Held"),
            StatusReasons.FirstDifference(proposed, D(Row("7", ChangeKind.Modified, F("Status", "Open", "Held"), F("Total", "10", "12")))));
        Assert.Equal(new DataDifference("field-new", "Order", "7", false, "Note"),
            StatusReasons.FirstDifference(proposed, D(Row("7", ChangeKind.Modified, F("Status", "Open", "Closed"), F("Total", "10", "12"), F("Note", null, "x")))));
    }

    [Fact]
    public void A_new_row_and_other_effects_are_differences_too()
    {
        var proposed = D(Row("+1", ChangeKind.Added, F("Status", null, "Open")));
        Assert.Equal(new DataDifference("gone", "Order", "+1", true), StatusReasons.FirstDifference(proposed, D(Row("+2", ChangeKind.Added, F("Status", null, "Open")))));
        Assert.Equal(new DataDifference("row-new", "Order", "+2", true),
            StatusReasons.FirstDifference(proposed, D(Row("+1", ChangeKind.Added, F("Status", null, "Open")), Row("+2", ChangeKind.Added))));
        Assert.Equal(new DataDifference("row-new", "Order", "8", false),
            StatusReasons.FirstDifference(proposed, D(Row("+1", ChangeKind.Added, F("Status", null, "Open")), Row("8", ChangeKind.Modified))));
        Assert.Equal(new DataDifference("row-new", "Invoice", "+1", true),
            StatusReasons.FirstDifference(proposed, D(Row("+1", ChangeKind.Added, F("Status", null, "Open")), new EntityChange("Invoice", "+1", ChangeKind.Added, []))));

        var mail = new Diff([], [new PlannedEffect("email", "Hi")]);
        Assert.Null(StatusReasons.FirstDifference(mail, new Diff([], [new PlannedEffect("email", "Hi")])));
        Assert.Equal(new DataDifference("effects", "", "", false), StatusReasons.FirstDifference(mail, new Diff([], [new PlannedEffect("email", "Bye")])));
        Assert.Equal(new DataDifference("effects", "", "", false), StatusReasons.FirstDifference(mail, Diff.Empty));
        Assert.Equal(new DataDifference("effects", "", "", false), StatusReasons.FirstDifference(Diff.Empty, mail));
    }

    [Fact]
    public void An_effect_reads_the_new_row_in_words_and_masks_every_field()
    {
        Assert.Equal("{{field Customer 2 Email}}", EffectText.FieldToken("Customer", "2", "Email"));
        Assert.Equal("Refund the new refund to *** for 17, then the new order line 2 and the new refund 3.",
            EffectText.ForPeople("Refund {{ref Refund +1}} to {{field Customer 2 Email}} for {{ref Order 17}}, then {{ref OrderLine +2}} and {{ref Refund +3}}."));
        Assert.Equal("Nothing to replace.", EffectText.ForPeople("Nothing to replace."));
    }

    [Fact]
    public void The_fields_an_effect_names_are_listed_once_each()
    {
        var text = "To {{field Customer 2 Email}} and {{field Customer +1 Phone}}, again {{field Customer 2 Email}}; not {{ref Order 1}}.";
        Assert.Equal([new EffectField("Customer", "2", "Email"), new EffectField("Customer", "+1", "Phone")], EffectText.Fields(text));
        Assert.Equal("To a@x and Customer/+1/Phone, again a@x; not {{ref Order 1}}.",
            EffectText.ReplaceFields(text, f => f.Field == "Email" ? "a@x" : $"{f.Entity}/{f.Key}/{f.Field}"));
    }
}
