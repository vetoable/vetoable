namespace Vetoable;

/// <summary>
/// What the system decided about a change and why (ADR 0016 §19): the sentences stored as its StatusReason, and their codes
/// for people's windows. A rejection is not here: what the rejecter typed is a person's reason.
/// </summary>
internal static class StatusReasons
{
    public const string DataChanged = "The data changed while this waited, so nothing was applied. Ask for it again to apply it to the data as it is now.";
    public const string CodeChanged = "The app's code for this action changed while it waited, so nothing was applied. Ask for it again.";
    public const string Expired = "Nobody decided in time, so nothing was applied.";
    public const string TooOld = "The approval is too old to apply, so nothing was applied. Ask for it again.";
    public const string AuthorLostRight = "The person who asked no longer has the right to, so nothing was applied.";
    /// <summary>The entity became read-only for assistants while an assistant's suggestion waited (ADR 0033): the sentence of the refusal, and that nothing was applied.</summary>
    public static string ReadOnlyNow(string refusal) => $"{refusal} Nothing was applied.";
    public static string ApproverLostRight(string approver) => $"{approver}, who approved it, no longer has the right to, so nothing was applied.";
    /// <summary>An approval that was given for a different diff than the one about to be applied (ADR 0029 §6): the stored suggestion and its approvals do not agree.</summary>
    public static string ApprovedAnotherChange(string approver) => $"The approval of {approver} was given for a different change than this one{AnotherChangeSuffix}";
    private const string AnotherChangeSuffix = ", so nothing was applied. Verify the audit log.";
    /// <summary>The stored suggestion is not the one its audit entries describe (ADR 0029 §9): apply refuses it; the parts are named.</summary>
    public static string NotWhatTheLogSays(IEnumerable<string> elements) => $"{NotTheLogsPrefix}{string.Join(", ", elements)}), so nothing was applied. Verify the audit log.";
    private const string NotTheLogsPrefix = "The stored suggestion is not the one its audit log describes (";
    private const string GaveUpPrefix = "Gave up after ";
    private const string BeingAppliedPrefix = "This is being applied right now";
    /// <summary>
    /// Said on the answer to a press on Apply that found another runner applying the suggestion and waited in vain (ADR 0032):
    /// never stored. The runner may be slow, or it stopped in the middle and its hold has that long left.
    /// </summary>
    public static string BeingApplied(TimeSpan left) =>
        $"{BeingAppliedPrefix}, so nothing was started a second time. If it still says approved in {Wait(left)}, press Apply again.";
    private static string Wait(TimeSpan left) => left <= TimeSpan.FromSeconds(1) ? "a moment"
        : left < TimeSpan.FromSeconds(90) ? $"about {Math.Ceiling(left.TotalSeconds / 10) * 10:0} seconds"
        : $"about {Math.Ceiling(left.TotalMinutes):0} minutes";
    public static string GaveUp(int attempts, string reason) => $"{GaveUpPrefix}{attempts} attempts. {reason}";

    public const string MovedLead = "The data changed while this waited, so nothing was applied: ";
    public const string Again = " Ask for it again to apply it to the data as it is now.";
    public const string MarkVolatile = " That value differs every run - mark it volatile in vetoable.json.";

    /// <summary>The first difference between the proposal and the apply run (ADR 0021 §4), as data; null when none is found.</summary>
    public static DataDifference? FirstDifference(Diff proposed, Diff now)
    {
        // The app's declaration of fields it stamps changed for an entity of this change (ADR 0028 §8): said before anything else moved.
        if (!proposed.Declared.Order(StringComparer.Ordinal).SequenceEqual(now.Declared.Order(StringComparer.Ordinal)))
        {
            var moved = proposed.Declared.Except(now.Declared).Concat(now.Declared.Except(proposed.Declared)).Select(d => d[..d.IndexOf('.')]).FirstOrDefault() ?? "";
            return new("declaration", moved, "", false);
        }
        foreach (var p in proposed.Changes)
        {
            var added = p.Kind == ChangeKind.Added;
            if (now.Changes.FirstOrDefault(c => c.Entity == p.Entity && c.Key == p.Key) is not { } n) return new("gone", p.Entity, p.Key, added);
            foreach (var f in p.Fields)
            {
                var m = n.Fields.FirstOrDefault(x => x.Field == f.Field);
                if (m is null) return new("field-gone", p.Entity, p.Key, added, f.Field);
                if (m.Before != f.Before) return new("was", p.Entity, p.Key, added, f.Field, f.Before, m.Before);
                if (m.After != f.After) return new("would-be", p.Entity, p.Key, added, f.Field, f.After, m.After);
            }
            if (n.Fields.FirstOrDefault(x => p.Fields.All(f => f.Field != x.Field)) is { } extra) return new("field-new", p.Entity, p.Key, added, extra.Field);
        }
        if (now.Changes.FirstOrDefault(c => proposed.Changes.All(p => p.Entity != c.Entity || p.Key != c.Key)) is { } row)
            return new("row-new", row.Entity, row.Key, row.Kind == ChangeKind.Added);
        return proposed.Effects.Count != now.Effects.Count || proposed.Effects.Zip(now.Effects).Any(x => x.First != x.Second)
            ? new("effects", "", "", false) : null;
    }

    /// <summary>The code and the sentence of what the system decided; null for a rejection or nothing decided.</summary>
    public static (string Code, string Text)? Of(ChangeSet cs) => (cs.Status, cs.StatusReason) switch
    {
        (_, null or "") => null, // a rejection falls through to the end: its reason is the rejecter's
        (ChangeSetStatus.Stale, CodeChanged) => ("code-changed", CodeChanged),
        (ChangeSetStatus.Stale, _) => ("data-changed", DataChanged),
        (ChangeSetStatus.Expired, TooOld) => ("too-old", TooOld),
        (ChangeSetStatus.Expired, _) => ("expired", Expired),
        (ChangeSetStatus.Failed, AuthorLostRight) => ("no-permission", AuthorLostRight),
        (ChangeSetStatus.Failed, var r) when r!.EndsWith("no longer has the right to, so nothing was applied.", StringComparison.Ordinal) => ("no-permission", r),
        (ChangeSetStatus.Failed, var r) when r!.StartsWith(NotTheLogsPrefix, StringComparison.Ordinal) => ("record-mismatch", r),
        (ChangeSetStatus.Failed, var r) when r!.EndsWith(AnotherChangeSuffix, StringComparison.Ordinal) => ("approval-mismatch", r),
        (ChangeSetStatus.Failed, var r) when r!.StartsWith(GaveUpPrefix, StringComparison.Ordinal) => ("gave-up", r),
        (ChangeSetStatus.Failed, var r) => ("refused", r!),
        (ChangeSetStatus.Reverted, var r) => ("taken-back", r!),
        (ChangeSetStatus.Applied, var r) => ("in-force-again", r!),
        (ChangeSetStatus.Approved, var r) when r!.StartsWith(BeingAppliedPrefix, StringComparison.Ordinal) => ("being-applied", r),
        (ChangeSetStatus.Approved, var r) => ("retrying", r!),
        _ => null,
    };

}
