using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Fields the app or its framework writes on every save (ADR 0028): declared with <c>[Stamped(kind)]</c> or
/// <c>"stamped": "time" | "person" | "token"</c> in vetoable.json. Their values are not part of the approval: the diff and the
/// fingerprint read "(set when applied)" (on updated rows and inserted rows), the applied diff keeps the real values, and
/// <see cref="Verify"/> refuses a run whose stamped field holds anything but a time, a person or a token as declared.
/// </summary>
internal sealed class StampedColumns
{
    public const string Placeholder = VolatileColumns.Placeholder;

    /// <summary>How far a stamped time may be from the clock when the run ends. Clocks differ by seconds; a run lasts seconds.</summary>
    public static readonly TimeSpan ClockWindow = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, Dictionary<string, StampKind>> _byEntity = new(StringComparer.Ordinal);

    public static StampedColumns None { get; } = new();

    /// <summary>The stamped fields of an entity, by path, with their kind; null when it has none.</summary>
    public IReadOnlyDictionary<string, StampKind>? Of(string entity) => _byEntity.GetValueOrDefault(entity);

    public bool Any => _byEntity.Count > 0;

    public static StampedColumns Build(IModel model, VetoableJson? json)
    {
        var result = new StampedColumns();
        var problems = new List<string>();
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t)))
        {
            var name = t.ClrType.Name;
            var declared = json?.Entity(name)?.Fields;
            var known = NestedFields.Of(t).Where(f => !f.Property.IsShadowProperty()).ToDictionary(f => f.Path, StringComparer.Ordinal);
            foreach (var (path, f) in declared ?? [])
                if (f.Stamped is not null && !known.ContainsKey(path)) problems.Add($"{name}.{path} is stamped but is not a field of {name}");
            foreach (var (path, field) in known)
            {
                var fromAttribute = field.Info?.GetCustomAttribute<StampedAttribute>()?.Kind;
                var said = declared?.GetValueOrDefault(path)?.Stamped;
                StampKind? fromJson = null;
                if (said is not null)
                {
                    if (!Enum.TryParse<StampKind>(said, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                    {
                        problems.Add($"{name}.{path}: stamped '{said}' is not known; use \"time\", \"person\" or \"token\"");
                        continue;
                    }
                    fromJson = parsed;
                }
                if (fromAttribute is not null && fromJson is not null && fromAttribute != fromJson)
                    problems.Add($"{name}.{path}: the attribute says stamped {fromAttribute}, vetoable.json says '{said}'. Say it in one place");
                if ((fromAttribute ?? fromJson) is not { } kind) continue;
                if (Why(field.Property, kind, field.Info, declared?.GetValueOrDefault(path)) is { } why) { problems.Add($"{name}.{path} is stamped {kind.ToString().ToLowerInvariant()} but {why}"); continue; }
                if (!result._byEntity.TryGetValue(name, out var fields)) result._byEntity[name] = fields = new Dictionary<string, StampKind>(StringComparer.Ordinal);
                fields[path] = kind;
            }
        }
        if (problems.Count > 0) throw new InvalidOperationException("Stamped fields (ADR 0028): " + string.Join("; ", problems) + ".");
        return result;
    }

    /// <summary>Why this field may not be stamped as <paramref name="kind"/>, or null. Never a key, a foreign key, money or a direct edit.</summary>
    private static string? Why(IProperty p, StampKind kind, PropertyInfo? info, VetoableJson.JsonField? json)
    {
        if (p.IsKey()) return "it is a key: it means something to people";
        if (p.IsForeignKey()) return "it is a foreign key: it means something to people";
        if (info?.GetCustomAttribute<MoneyAttribute>() is not null || json?.Type == "money") return "it is money: an approver must see it";
        if (info?.GetCustomAttribute<DirectEditAttribute>() is not null || json?.DirectEdit == true) return "it is a direct edit: an approver must see it";
        var t = Nullable.GetUnderlyingType(DiffCapture.ProviderType(p)) ?? DiffCapture.ProviderType(p);
        var time = t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(DateOnly);
        var text = t == typeof(string) || t == typeof(Guid) || t == typeof(int) || t == typeof(long);
        return kind switch
        {
            StampKind.Time when !time => $"it holds {t.Name}, not a date or time",
            StampKind.Person when !text => $"it holds {t.Name}, not a text, Guid or number that names a person",
            // Only what EF itself knows as a concurrency token: a counter, a status or a tenant id written unseen is not a stamp.
            StampKind.Token when !p.IsConcurrencyToken => "it is not a concurrency token (EF Core's IsConcurrencyToken): a token declaration would let any value of it be written unseen",
            StampKind.Token when !(t == typeof(Guid) || t == typeof(byte[]) || t == typeof(long) || t == typeof(int) || t == typeof(string))
                => $"it holds {t.Name}: a token is a Guid, bytes, a number or a string",
            _ => null,
        };
    }

    /// <summary>
    /// A stamped field a global query filter reads (the soft-delete filter on <c>DeletedAt</c>) is the row's existence: it is never
    /// compared, so a change to it would be written unseen. Stops startup (ADR 0028 §9).
    /// </summary>
    public void RefuseFilterColumns(IModel model) => RefuseFilterColumns(model, QueryFilters);

    /// <summary>
    /// The same, through a lookup of the filters of a type: null when this EF Core has no member Vetoable knows to ask. Then, with any
    /// stamped field declared, startup stops: a check that cannot be made is not a check that passed (fail closed).
    /// </summary>
    internal void RefuseFilterColumns(IModel model, Func<IReadOnlyEntityType, IEnumerable<LambdaExpression>?> filtersOf)
    {
        var problems = new List<string>();
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t)))
        {
            if (Of(t.ClrType.Name) is not { } stamped) continue;
            foreach (var declaring in t.GetAllBaseTypesInclusive())
            {
                if (filtersOf(declaring) is not { } filters)
                    throw new InvalidOperationException("Stamped fields (ADR 0028): Vetoable cannot check whether a global query filter reads them, because it does not know how to ask "
                        + $"this version of EF Core ({typeof(DbContext).Assembly.GetName().Version}) for the filters of {declaring.DisplayName()}. A stamped field a soft-delete filter reads "
                        + "would change a row's existence unseen, so the app does not start. Remove the stamped declarations, or use a version of Vetoable that knows this EF Core.");
                foreach (var filter in filters)
                    foreach (var path in stamped.Keys.Where(ScopeReads.Of(filter).Contains)) problems.Add($"{t.ClrType.Name}.{path}");
            }
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("Stamped fields (ADR 0028): a global query filter reads " + string.Join(", ", problems.Distinct())
                + ", which is stamped and never compared: a change to it would hide or show a row unseen. Declare the soft-delete flag (IsDeleted) ordinary, and stamp only the time and the person.");
    }

    /// <summary>The query filters declared on a type, through the API of the EF version at run time (named filters came with EF 10); null: no known member.</summary>
    private static IEnumerable<LambdaExpression>? QueryFilters(IReadOnlyEntityType t)
    {
        var declared = typeof(IReadOnlyEntityType).GetMethod("GetDeclaredQueryFilters", Type.EmptyTypes);
        if (declared is not null)
        {
            var result = new List<LambdaExpression>();
            if (declared.Invoke(t, null) is System.Collections.IEnumerable filters)
                foreach (var f in filters)
                    if (f?.GetType().GetProperty("Expression")?.GetValue(f) is LambdaExpression e) result.Add(e);
            return result;
        }
        if (typeof(IReadOnlyEntityType).GetMethod("GetQueryFilter", Type.EmptyTypes) is { } one)
            return one.Invoke(t, null) is LambdaExpression single ? [single] : [];
        return null;
    }

    /// <summary>The declarations of one entity as the fingerprint carries them, "Entity.Field:kind"; none for an entity that declares nothing.</summary>
    public IEnumerable<string> Declarations(string entity) =>
        Of(entity)?.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{entity}.{f.Key}:{f.Value}") ?? [];

    /// <summary>A stamped field is not compared, so a row scope that reads it would be decided on a value nobody approved (ADR 0028 §8).</summary>
    public void RefuseScopeColumns(IModel model, RowScopes scopes)
    {
        var problems = new List<string>();
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t)))
        {
            if (Of(t.ClrType.Name) is not { } stamped) continue;
            LambdaExpression? scope;
            try { scope = scopes.For(t.ClrType, Principal.Human("vetoable:probe")); } catch (Exception) { continue; }
            if (scope is null) continue;
            var read = ScopeReads.Of(scope);
            foreach (var path in stamped.Keys.Where(read.Contains)) problems.Add($"{t.ClrType.Name}.{path}");
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("Stamped fields (ADR 0028): a row scope reads " + string.Join(", ", problems) + ", which is stamped and never compared. Take it out of the scope or out of \"stamped\".");
    }

    /// <summary>
    /// A value of a stamped field as the proposal and the fingerprint show it: "(set when applied)" for any value that is set; a
    /// field that is not stamped keeps its value. An empty value stays empty, so setting and clearing a stamp still differ.
    /// </summary>
    public string? Shown(string entity, string path, string? value) =>
        value is not null && Of(entity)?.ContainsKey(path) == true ? Placeholder : value;

    /// <summary>What the run knows that a stamped value may legitimately be.</summary>
    public sealed record Context(DateTimeOffset Now, IReadOnlyList<DateTimeOffset> RecordedTimes, IReadOnlySet<string> People, TimeZoneInfo? Zone = null);

    /// <summary>
    /// A stamped value must be what its kind says (ADR 0028 §3): a time near the clock (or one recorded by IVetoableValues), a person
    /// of this change (its author, an approver, the one who applied it), a token. Empty values and values that did not change pass.
    /// Returns what is wrong, as a sentence for people, or null.
    /// </summary>
    public string? Verify(string entity, string key, string path, StampKind kind, string? before, string? after, Context run)
    {
        if (string.IsNullOrWhiteSpace(after) || after == before || after == Placeholder) return null;
        var ok = kind switch
        {
            StampKind.Time => NearClock(after, run),
            StampKind.Person => run.People.Contains(after),
            _ => IsToken(after),
        };
        if (ok) return null;
        return kind switch
        {
            StampKind.Time => $"{entity} {key} {path} is stamped as a time, but was set to a time far from the clock. A stamped time is the time of the change.",
            StampKind.Person => $"{entity} {key} {path} is stamped as a person, but was set to someone who is not part of this change (its author, an approver or the one who applied it).",
            _ => $"{entity} {key} {path} is stamped as a token, but was set to something that is not a token (a Guid, a number or bytes).",
        };
    }

    /// <summary>
    /// A time with an offset is compared as the instant it is. A time without one (a local <c>DateTime.Now</c> read back from a column
    /// without an offset) is read both ways, as UTC and in the app's own zone: either may be near the clock. Fail closed otherwise.
    /// </summary>
    private static bool NearClock(string text, Context run)
    {
        var c = CultureInfo.InvariantCulture;
        if (DateOnly.TryParseExact(text, "O", c, DateTimeStyles.None, out var day))
        {
            var today = DateOnly.FromDateTime(run.Now.UtcDateTime).DayNumber;
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(run.Now, run.Zone ?? TimeZoneInfo.Local).DateTime).DayNumber;
            return Math.Abs(day.DayNumber - today) <= 1 || Math.Abs(day.DayNumber - local) <= 1;
        }
        bool Near(DateTimeOffset t) => Math.Abs((t - run.Now).Ticks) <= ClockWindow.Ticks || run.RecordedTimes.Any(r => Math.Abs((t - r).Ticks) <= 10 * TimeSpan.TicksPerMillisecond);
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(Z|[+-]\d\d:\d\d)\z"))
            return DateTimeOffset.TryParse(text, c, DateTimeStyles.RoundtripKind, out var withOffset) && Near(withOffset);
        if (!DateTime.TryParse(text, c, DateTimeStyles.RoundtripKind, out var parsed)) return false;
        if (Near(new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Utc)))) return true;
        try { return Near(new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(parsed, run.Zone ?? TimeZoneInfo.Local), TimeSpan.Zero)); }
        catch (ArgumentException) { return false; } // a time that does not exist in that zone
    }

    /// <summary>A Guid, a whole number, or the closed form Vetoable writes for bytes: <c>sha256:&lt;64 hex&gt; (n bytes)</c>.</summary>
    private static bool IsToken(string text) =>
        Guid.TryParse(text, out _) || long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
        || System.Text.RegularExpressions.Regex.IsMatch(text, @"\Asha256:[0-9a-f]{64} \(\d+ bytes\)\z");
}
