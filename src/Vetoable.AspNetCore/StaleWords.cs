namespace Vetoable.AspNetCore;

/// <summary>
/// A stale change's reason, written for one person from the difference kept on the change (ADR 0021 §4): the key only if they
/// may read it, the values only if they may read the field (else ***), each through the value safety net; an entity they may
/// not read is "a record you may not see". Nothing is parsed back out of a sentence.
/// </summary>
internal static class StaleWords
{
    public static async Task<string> ForAsync(DataDifference d, PersonFieldPolicy fields, Func<string, string> safetyNet,
        Vetoable.EntityFrameworkCore.VolatileColumns? rules, CancellationToken ct, Diff? diff = null)
    {
        if (d.Kind == "declaration") return StatusReasons.MovedLead + $"the app's declaration of fields set when applied changed for {d.Entity}." + StatusReasons.Again;
        if (d.Kind == "effects") return StatusReasons.MovedLead + "what it would send differs." + StatusReasons.Again;
        if (!await fields.MayReadEntityAsync(d.Entity, ct)) return StatusReasons.MovedLead + "a record you may not see changed." + StatusReasons.Again;
        var row = (diff is null ? d.Key.StartsWith('+') : RecordRef.IsNotARecordYet(diff, d.Entity, d.Key)) ? $"{d.Entity} (new)" : await fields.MayReadKeyAsync(d.Entity, ct) ? $"{d.Entity} #{d.Key}" : d.Entity;
        var may = d.Field is not null && await fields.MayReadAsync(d.Entity, d.Field, ct);
        // A sensitive field the person may read shows its own value; any other value passes the safety net (values of other
        // sensitive fields inside it read ***).
        var own = d.Field is not null && fields.IsSensitive(d.Entity, d.Field);
        string Value(string? v) => v is null ? "empty" : !may ? "***" : own ? v : safetyNet(v);
        var what = d.Kind switch
        {
            "was" => $"{row} {d.Field} was {Value(d.Proposed)} at proposal, now {Value(d.Now)}",
            "would-be" => $"{row} {d.Field} would be {Value(d.Proposed)} at proposal, now {Value(d.Now)}",
            "gone" => $"{row} is no longer changed",
            "field-gone" => $"{row} {d.Field} no longer changes",
            "field-new" => $"{row} {d.Field} changes now too",
            _ => $"{row} changes now too",
        };
        // Only for a column the volatile rules would accept (ADR 0021 §1): never a business value.
        var everyRun = d.AddedRow && d.Field is not null && d.Kind is "was" or "would-be" && rules?.WouldAccept(d.Entity, d.Field) == true
                       && (Guid.TryParse(d.Proposed ?? d.Now, out _) || DateTime.TryParse(d.Proposed ?? d.Now, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _));
        return StatusReasons.MovedLead + what + "." + (everyRun ? StatusReasons.MarkVolatile : "") + StatusReasons.Again;
    }
}
