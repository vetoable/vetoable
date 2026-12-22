using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>A text written for people by the server: windows translate by <see cref="Code"/> with <see cref="Params"/>, else show <see cref="Text"/>.</summary>
public sealed record ServerText(string Code, IReadOnlyDictionary<string, string> Params, string Text);

/// <summary>A changed field ready for people (ADR 0016 §5): values stay invariant; <see cref="Type"/> says how to show them.</summary>
public sealed record PersonFieldChange(string Field, string? Before, string? After, string? Ref, string Label, string Type, string? Currency, string? Now)
{
    /// <summary>
    /// A field its package marked <c>[Technical]</c> (an epoch, a revision): the card sends it, flagged, so a window may fold it and an approver can still
    /// open it. It is in the diff and the fingerprint like any other (ADR 0026 point 21).
    /// </summary>
    public bool IsTechnical { get; init; }
}

public sealed record PersonEntityChange(string Entity, string Key, ChangeKind Kind, IReadOnlyList<PersonFieldChange> Fields)
{
    /// <summary>The entity in people's words ("OrderLine" reads "Order line", ADR 0016 §18).</summary>
    public string EntityLabel { get; init; } = PersonCard.EntityLabel(Entity);

    /// <summary>The record's name for people ("Adventurer GPS Watch", ADR 0019 §7); *** when its field is not for this person; null: none.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// The row belongs to an entity its package marked <c>[Technical]</c> (a counter row an apply updates): people need not read it, so a window may
    /// fold it. It stays in the diff and the fingerprint (ADR 0026 point 28). False for the app's own entities.
    /// </summary>
    public bool IsTechnical { get; init; }

    /// <summary>The key is the placeholder of a row the change creates (the diff's own mark, <see cref="RecordRef.IsNotARecordYet(EntityChange)"/>): it names no data. Not sent.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool NotARecordYet { get; init; }

    /// <summary>A row inserted into an event-log or outbox table, in one line: "Will notify: ProductPriceChanged" (ADR 0021 §2).</summary>
    public string? Notice { get; init; }

    /// <summary>With <see cref="Notice"/>: the event's payload for a disclosure, through the value safety net.</summary>
    public string? Payload { get; init; }

    /// <summary>
    /// A changed row whose only changes are stamped fields that stay set (the app's own last-edited time or person): the card folds such rows
    /// into one line per entity type (ADR 0028 §3). A stamp going from empty to set, or back, is a change and is never folded.
    /// </summary>
    public bool StampedOnly { get; init; }

    /// <summary>On the change's own answer, while it waits: the record's name now when it differs from <see cref="DisplayName"/>.</summary>
    public string? DisplayNameNow { get; init; }
}

/// <summary>A planned effect for people: its kind and its text (ADR 0016 §12-13); never its payload, which is the handler's.</summary>
public sealed record PersonEffect(string Kind, string Text);

/// <summary>What the card shows besides the change itself: words, types and the data as it is now (ADR 0016 §5).</summary>
internal static partial class PersonCard
{
    /// <summary>About as much of the reason as a list row or a compact card shows; the windows shorten it there (rehearsal 3).</summary>
    public const int SummaryLength = 120;

    /// <summary>The reason as sent: whole, so the full card shows it all (rehearsal 3: "…under…" cut mid-sentence); a bound only.</summary>
    public const int ReasonLength = 1000;

    /// <summary>The sources of the words; each may be missing (a host without the semantic model gets plain names).</summary>
    public sealed record Sources(ActionRegistry? Registry, SemanticModel? Model, string? Currency, AgentProfiles? Agents = null, VolatileColumns? Volatile = null,
        IPackageEntityMap? Packages = null);

    public static string ActionLabel(string action, Sources s) =>
        s.Registry?.Actions.FirstOrDefault(a => a.Name == action) is { } a && (a.Attribute.Label ?? a.Attribute.Description) is { Length: > 0 } words
            ? words
            : s.Model?.Action(action)?.Description is { Length: > 0 } d ? d : Words(action.Replace('.', ' ').Replace('_', ' '));

    /// <summary>
    /// "Restock · Adventurer GPS Watch", "Refund $86.40 · Order 10249": the label, its money arguments, the existing records it
    /// changes (up to two) by name (ADR 0019 §7), else by label and key.
    /// </summary>
    /// <param name="hiddenKeys">Entities whose key the person may not read (<see cref="PersonFieldPolicy"/>); without it, every sensitive key.</param>
    /// <param name="hiddenNames">Entities whose display field the person may not read: label and key instead.</param>
    public static string Title(ChangeSet cs, IReadOnlyList<EntityChange> readable, Sources s, string? originalTitle, IReadOnlySet<string>? hiddenKeys = null,
        IReadOnlySet<string>? hiddenNames = null)
    {
        if (cs.RevertOf is not null) return "Take back: " + (originalTitle ?? "a change");
        var parts = new List<string> { ActionLabel(cs.Action.ActionName, s) + Amounts(cs, s) };
        var rows = readable.Where(c => c.Kind != ChangeKind.Added)
            .Select(c => (Key: hiddenKeys?.Contains(c.Entity) ?? s.Model?.Entity(c.Entity)?.Fields.Any(f => f.IsKey && f.Sensitive) == true ? "***" : c.Key, Change: c))
            .Select(x => x.Change.DisplayName is { } name && hiddenNames?.Contains(x.Change.Entity) != true
                ? $"{name} · #{x.Key}" // the key too: two records may have the same name (ADR 0019 §7)
                : $"{EntityLabel(x.Change.Entity, s)} {x.Key}").Distinct().ToList();
        parts.AddRange(rows.Take(2));
        if (rows.Count > 2) parts.Add($"{rows.Count - 2} more");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The asker's reason, to tell similar changes apart ("Napkins never arrived"): the argument named reason (ADR 0019 §8),
    /// else its first free-text argument.
    /// </summary>
    public static string? Summary(ChangeSet cs, Sources s)
    {
        var text = s.Model?.Action(cs.Action.ActionName)?.Parameters.Where(p => p.Type == SemanticType.String).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var arg in Arguments(cs).OrderBy(a => string.Equals(a.Name, "reason", StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            if (arg.Value.ValueKind == JsonValueKind.String && (text is null || text.Contains(arg.Name)) && arg.Value.GetString() is { Length: > 0 } v)
                return v.Length <= ReasonLength ? v : v[..(ReasonLength - 1)] + "…";
        return null;
    }

    public static ServerText WhyYou(ChangeSet cs, IActionCatalog? catalog)
    {
        var n = cs.RequiredApprovals;
        var p = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["required"] = n.ToString(CultureInfo.InvariantCulture), ["action"] = cs.Action.ActionName, ["category"] = cs.Action.Category.ToString(),
        };
        var approvals = n == 1 ? "1 approval" : $"{n} approvals";
        if (cs.RevertOf is { } original)
        {
            p["original"] = original.ToString();
            return new("revert", p, $"A take-back needs at least the approvals of the change it takes back: {approvals}.");
        }
        if (catalog?.Find(cs.Action.ActionName)?.RequiredApprovals == n) return new("declared", p, $"This action needs {approvals}: its code says so.");
        return cs.Action.Category switch
        {
            ActionCategory.Money when n >= 2 => new("money", p, $"It moves money, so it needs {approvals}."),
            ActionCategory.DecisionAboutPerson when n >= 2 => new("decision-about-person", p, $"It decides about a person, so it needs {approvals}."),
            _ => new("policy", p, $"The app's approval policy asks for {approvals} for this change."),
        };
    }

    /// <summary>
    /// A field of the suggestion that reads "(set when applied)" (ADR 0028 §2) because the app declares it stamped: not a value.
    /// The model decides: a field it knows as an ordinary one is a value, whatever its text (a title that really is
    /// "(set when applied)"; a field that was stamped when this was suggested and is not any more). The text alone decides only
    /// where the model does not have the field (a hidden one, an entity it does not know) or there is no model.
    /// </summary>
    internal static bool IsStamp(string entity, FieldChange f, SemanticModel? model) =>
        (f.Before == StampedColumns.Placeholder || f.After == StampedColumns.Placeholder)
        && (model?.Entity(entity)?.Fields.FirstOrDefault(x => x.Name == f.Field) is not { } known || known.Stamped is not null);

    /// <summary>
    /// Whether a field's value now makes the suggestion out of date, as the apply will judge it (ADR 0028 §3): its run is compared
    /// with the suggestion, where a stamped field that is set reads "(set when applied)" whatever it holds. So a stamp someone
    /// else's save moved is no difference; one that was set and is to be cleared, and is empty now, is. A field that is not
    /// stamped, and a stamp that was empty, are compared as they are.
    /// A deleted row's stamp takes the same branch: its after is empty, so it differs only when the stamp is empty already.
    /// </summary>
    internal static bool Moved(FieldChange f, string? now, bool stamp) =>
        stamp && f.Before == StampedColumns.Placeholder ? now is null && f.After is null : now != f.Before;

    /// <summary>The fields with labels and types; <paramref name="now"/> gives a row's values now (null: not read, or no such row).</summary>
    public static PersonEntityChange Entity(EntityChange c, Sources s, IReadOnlyDictionary<string, string?>? now) =>
        new(c.Entity, c.Key, c.Kind, c.Fields.Select(f =>
        {
            var entity = s.Model?.Entity(c.Entity);
            var field = entity?.Fields.FirstOrDefault(x => x.Name == f.Field);
            var type = TypeOf(field, entity, s.Model);
            var stamp = IsStamp(c.Entity, f, s.Model);
            var current = now is not null && now.TryGetValue(f.Field, out var v) && !(stamp && f.Before == StampedColumns.Placeholder) && v != f.Before ? v : null; // a stamp's value is never shown as "now"
            var label = s.Packages?.WordsOf(c.Entity)?.FieldLabels.GetValueOrDefault(f.Field) ?? Label(f.Field);
            return new PersonFieldChange(f.Field, f.Before, f.After, f.Ref, label, type, type == "money" ? field!.Currency ?? s.Currency : null, current)
            {
                IsTechnical = s.Packages?.WordsOf(c.Entity)?.Technical.Contains(f.Field) == true, // sent flagged, folded by a window
            };
        }).ToList())
        {
            EntityLabel = EntityLabel(c.Entity, s),
            NotARecordYet = RecordRef.IsNotARecordYet(c),
            IsTechnical = s.Packages?.WordsOf(c.Entity)?.TechnicalEntity == true,
            DisplayName = c.DisplayName,
            DisplayNameNow = now is not null && s.Model?.Entity(c.Entity)?.DisplayField is { } field && now.TryGetValue(field, out var name)
                             && name != c.DisplayName ? name : null, // renamed since it was proposed (ADR 0019 §7)
            StampedOnly = c.Kind == ChangeKind.Modified && c.Fields.Count > 0 && s.Model?.Entity(c.Entity) is { } owner
                          && c.Fields.All(f => owner.Fields.FirstOrDefault(x => x.Name == f.Field)?.Stamped is not null && (f.Before is null) == (f.After is null)),
            Notice = Event(c, s) is { } e ? $"Will notify: {e}" : null,
            Payload = Event(c, s) is null ? null : PayloadOf(c, s),
        };

    /// <summary>
    /// The event a row inserted into an event-log or outbox table announces (ADR 0021 §2): its type field's last name segment,
    /// without the IntegrationEvent suffix ("eShop....ProductPriceChangedIntegrationEvent" → "ProductPriceChanged").
    /// </summary>
    internal static string? Event(EntityChange c, Sources s)
    {
        if (c.Kind != ChangeKind.Added || s.Volatile is not { } v || !v.IsLogTable(c.Entity) || v.Of(c.Entity)?.EventTypeField is not { } field) return null;
        if (c.Fields.FirstOrDefault(f => f.Field == field)?.After is not { Length: > 0 } type) return null;
        var name = type[(type.LastIndexOfAny(['.', ':', '+']) + 1)..];
        foreach (var suffix in new[] { "IntegrationEvent", "Event" })
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)) { name = name[..^suffix.Length]; break; }
        return name;
    }

    /// <summary>The JSON payload of the row: a field with volatileJson paths, else Content, Body, Payload or Message.</summary>
    private static string? PayloadOf(EntityChange c, Sources s)
    {
        var named = s.Volatile?.Of(c.Entity)?.JsonPaths.Keys.FirstOrDefault();
        return c.Fields.FirstOrDefault(f => f.Field == named || named is null && f.Field is "Content" or "Body" or "Payload" or "Message")?.After;
    }

    /// <summary>Every sensitive value in the text as *** (ADR 0016 §11); the longest first, so a value inside another goes too.</summary>
    public static string Mask(string text, IReadOnlyCollection<string> values)
    {
        foreach (var v in values.Where(v => v.Length >= 3).OrderByDescending(v => v.Length))
            text = text.Replace(v, "***", StringComparison.OrdinalIgnoreCase);
        return text;
    }


    /// <summary>The same in JSON text (an audit entry, an event): a value as it is and as JSON writes it inside a string.</summary>
    public static string MaskJson(string json, IReadOnlyCollection<string> values) =>
        values.Count == 0 ? json : Mask(Mask(json, values), values.Select(v => System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(v)).ToList());

    /// <summary>A key, or a reference to another record, is text: "10249" is never "10,249" (sandbox review).</summary>
    private static string TypeOf(SemanticField? f, SemanticEntity? e, SemanticModel? model) => f switch
    {
        null => "text",
        _ when f.IsKey || e?.Relationships.Any(r => r.ForeignKey.Contains(f.Name)) == true || NamesAnEntity(f, model) => "text",
        { Money: true } => "money",
        { Type: SemanticType.Integer or SemanticType.Decimal } => "number",
        { Type: SemanticType.Boolean } => "boolean",
        { Type: SemanticType.DateTime } => "datetime",
        _ => "text",
    };

    /// <summary>
    /// A reference the model has no navigation for (ADR 0016 §18): a field named after an entity of the model and "Id"
    /// ("OrderId" when Order exists) - "10249" is a record's number, never "10,249".
    /// </summary>
    private static bool NamesAnEntity(SemanticField f, SemanticModel? model) =>
        f.Name.Length > 2 && f.Name.EndsWith("Id", StringComparison.Ordinal) && model?.Entity(f.Name[..^2]) is not null;

    /// <summary>An entity in people's words: "OrderLine" → "Order line", "Order" → "Order".</summary>
    public static string EntityLabel(string entity) => Words(entity);

    /// <summary>The same, with the words a package gave its own entity ([Label], ADR 0026 point 21).</summary>
    public static string EntityLabel(string entity, Sources s) => s.Packages?.WordsOf(entity)?.Label ?? Words(entity);

    /// <summary>"OrderId" → "Order", "CreditLimit" → "Credit limit".</summary>
    public static string Label(string field) => Words(field.Length > 2 && field.EndsWith("Id", StringComparison.Ordinal) ? field[..^2] : field);

    private static string Words(string name)
    {
        var s = CamelWords().Replace(name, " $1").Trim().ToLowerInvariant();
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    /// <summary>" $86.40": the money arguments ([Money] on the parameter), in the app's currency when it has one.</summary>
    private static string Amounts(ChangeSet cs, Sources s)
    {
        var money = s.Model?.Action(cs.Action.ActionName)?.Parameters.Where(p => p.Money).ToDictionary(p => p.Name, p => p.Currency, StringComparer.Ordinal);
        if (money is null || money.Count == 0) return "";
        var amounts = Arguments(cs).Where(a => money.ContainsKey(a.Name) && a.Value.ValueKind == JsonValueKind.Number)
            .Select(a => Money(a.Value.GetDecimal(), money[a.Name] ?? s.Currency));
        return string.Concat(amounts.Select(a => " " + a));
    }

    /// <summary>
    /// "$49.90", "€12.50", "¥500": as people write it, from the library's own table of symbols, so the server's culture (a
    /// container with invariant globalization included) changes nothing. A code the table does not know: "86.40 XQQ".
    /// </summary>
    public static string Money(decimal amount, string? currency)
    {
        if (currency is null) return amount.ToString("0.00", CultureInfo.InvariantCulture);
        if (!Symbols.TryGetValue(currency, out var c)) return $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency}";
        var number = amount.ToString(c.Decimals == 0 ? "#,0" : "#,0.00", CultureInfo.InvariantCulture);
        return c.Before ? c.Symbol + number : number + " " + c.Symbol;
    }

    private static readonly Dictionary<string, (string Symbol, int Decimals, bool Before)> Symbols = new(StringComparer.Ordinal)
    {
        ["USD"] = ("$", 2, true), ["EUR"] = ("€", 2, true), ["GBP"] = ("£", 2, true), ["JPY"] = ("¥", 0, true), ["CNY"] = ("CN¥", 2, true),
        ["CAD"] = ("CA$", 2, true), ["AUD"] = ("A$", 2, true), ["NZD"] = ("NZ$", 2, true), ["HKD"] = ("HK$", 2, true), ["SGD"] = ("S$", 2, true),
        ["MXN"] = ("MX$", 2, true), ["BRL"] = ("R$", 2, true), ["INR"] = ("₹", 2, true), ["KRW"] = ("₩", 0, true), ["ILS"] = ("₪", 2, true),
        ["CHF"] = ("CHF ", 2, true), ["SEK"] = ("kr", 2, false), ["NOK"] = ("kr", 2, false), ["DKK"] = ("kr.", 2, false), ["PLN"] = ("zł", 2, false),
        ["CZK"] = ("Kč", 2, false), ["UAH"] = ("₴", 2, true), ["TRY"] = ("₺", 2, true), ["ZAR"] = ("R", 2, true),
    };

    private static IEnumerable<JsonProperty> Arguments(ChangeSet cs)
    {
        using var doc = JsonDocument.Parse(cs.Action.ArgumentsJson);
        return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone().EnumerateObject().ToList() : [];
    }

    [GeneratedRegex("(?<!^)([A-Z])")]
    private static partial Regex CamelWords();
}
