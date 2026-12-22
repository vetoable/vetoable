using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The app's own event-log and outbox tables are hidden from agents by default (ADR 0019 §6): their rows are messages to
/// other systems, not business data. Known libraries by assembly, else exact names; no column heuristics. "hidden": false in
/// vetoable.json shows one again; people still see every row a change writes there.
/// </summary>
internal static partial class LogTables
{
    private static readonly string[] Libraries = ["MassTransit", "DotNetCore.CAP", "NServiceBus", "Wolverine", "IntegrationEventLogEF"];

    /// <summary>Why this entity is hidden without being asked, or null: "from MassTransit", "its name IntegrationEventLog".</summary>
    public static string? Why(Type clr, string? table)
    {
        var assembly = clr.Assembly.GetName().Name ?? "";
        if (Libraries.FirstOrDefault(l => assembly == l || assembly.StartsWith(l + ".", StringComparison.Ordinal)) is { } library) return $"from {library}";
        if (Names().IsMatch(clr.Name)) return $"its name {clr.Name}";
        if (table is not null && Names().IsMatch(table)) return $"its table {table}";
        return null;
    }

    internal static string? Why(IEntityType t) => Why(t.ClrType, t.GetTableName());

    /// <summary>The startup note: what was hidden and why (one line).</summary>
    internal static string? Note(IEnumerable<string> hidden) => hidden.ToList() is { Count: > 0 } list
        ? $"Hidden from agents as the app's event log or outbox: {string.Join(", ", list)}. \"hidden\": false in vetoable.json shows one again."
        : null;

    [GeneratedRegex(@"^(?:(?:Integration)?EventLog(?:Entry|Entries|s)?|IntegrationEvents?|Outbox(?:es)?|Outbox(?:Message|State|Record)s?|OutboxEntry|OutboxEntries|Inbox(?:es)?|Inbox(?:State|Message)s?|DomainEvents?)$|_(?:outgoing|incoming)_envelopes$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Names();
}
