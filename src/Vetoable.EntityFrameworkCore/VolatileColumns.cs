using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Values new on every run (ADR 0021 §1): on rows a change inserts, in event-log and outbox tables or where declared, Guid and
/// date/time columns plus a string named ...TransactionId. The diff and the fingerprint show "(set when applied)"; the applied
/// diff keeps the real values. Presets for eShop's IntegrationEventLogEntry and MassTransit's OutboxMessage.
/// </summary>
internal sealed class VolatileColumns
{
    public const string Placeholder = "(set when applied)";

    /// <summary>What one entity has: its volatile fields, JSON paths per string field, and the field holding its event type.</summary>
    public sealed record Entity(IReadOnlySet<string> Fields, IReadOnlyDictionary<string, IReadOnlyList<string>> JsonPaths, string? EventTypeField);

    private readonly Dictionary<string, Entity> _byName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _logTables = new(StringComparer.Ordinal);
    private readonly HashSet<(string, string)> _acceptable = new();

    /// <summary>Would the volatile rules accept this field if it were declared (ADR 0021 §1)? For the stale hint (§4).</summary>
    public bool WouldAccept(string entity, string field) => _acceptable.Contains((entity, field));

    public Entity? Of(string entity) => _byName.GetValueOrDefault(entity);

    /// <summary>An event-log or outbox table (ADR 0019 §6) by the entity's name in diffs.</summary>
    public bool IsLogTable(string entity) => _logTables.Contains(entity);

    public static VolatileColumns Build(IModel model, VetoableJson? json)
    {
        var result = new VolatileColumns();
        var problems = new List<string>();
        foreach (var t in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && (!VetoableModelBuilderExtensions.IsVetoableEntity(t) || IsPackageEntity(t))))
        {
            var name = t.ClrType.Name;
            var log = LogTables.Why(t) is not null;
            if (log) result._logTables.Add(name);
            foreach (var p in t.GetProperties().Where(p => Accepts(p, log))) result._acceptable.Add((name, p.Name));
            var fields = new HashSet<string>(StringComparer.Ordinal);
            var paths = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            string? eventType = null;
            if (Preset(t) is { } preset)
            {
                foreach (var f in preset.Fields.Where(f => t.FindProperty(f) is not null)) fields.Add(f);
                foreach (var (f, p) in preset.JsonPaths.Where(p => t.FindProperty(p.Key) is not null)) paths[f] = p;
                eventType = t.FindProperty(preset.EventTypeField!) is not null ? preset.EventTypeField : null;
            }
            foreach (var p in IsPackageEntity(t) ? t.GetProperties().Where(p => p.PropertyInfo?.GetCustomAttribute<VariesPerRunAttribute>() is not null) : []) // ADR 0026 point 20
            {
                if (p.IsKey() || p.IsForeignKey() || (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) != typeof(Guid))
                    throw new InvalidOperationException($"{name}.{p.Name} is marked [VariesPerRun] but is not a Guid field that is neither a key nor a foreign key (ADR 0021, ADR 0026 point 20).");
                fields.Add(p.Name);
            }
            var declared = json?.Entity(name);
            if (declared?.EventType is { } et)
            {
                if (t.FindProperty(et) is not { } etp || etp.ClrType != typeof(string)) problems.Add($"{name}.eventType: {et} is not a string field of {name}");
                else if (!log) problems.Add($"{name}.eventType: {name} is not an event-log or outbox table");
                else eventType = et;
            }
            foreach (var (field, f) in declared?.Fields ?? [])
            {
                var p = t.FindProperty(field);
                if (f.Volatile == true)
                {
                    if (p is null) problems.Add($"{name}.{field} is volatile but is not a field of {name}");
                    else if (p.IsKey() || p.IsForeignKey()) problems.Add($"{name}.{field} is volatile but is a {(p.IsKey() ? "key" : "foreign key")}: it means something to people");
                    else if (!Accepts(p, log)) problems.Add(log
                        ? $"{name}.{field} is volatile but is {p.ClrType.Name}: only Guid and date/time fields, or a string named ...TransactionId"
                        : $"{name}.{field} is volatile but {name} is not an event-log or outbox table: there only a Guid may be volatile");
                    else fields.Add(field);
                }
                if (f.VolatileJson is { Count: > 0 } jp)
                {
                    if (p is null || p.ClrType != typeof(string)) problems.Add($"{name}.{field} has volatileJson but is not a string field");
                    else paths[field] = jp;
                }
            }
            if (fields.Count > 0 || paths.Count > 0 || eventType is not null) result._byName[name] = new Entity(fields, paths, eventType);
        }
        if (problems.Count > 0) throw new InvalidOperationException("vetoable.json: " + string.Join("; ", problems) + " (ADR 0021).");
        return result;
    }

    /// <summary>
    /// Only values that mean nothing to people (ADR 0021 §1): never a key or a foreign key; in an event-log or outbox table a Guid, a
    /// date/time or a string named ...TransactionId; in any other table only a Guid (a business date is a business value).
    /// </summary>
    private static bool Accepts(IProperty p, bool log)
    {
        if (p.IsKey() || p.IsForeignKey()) return false;
        var t = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
        if (t == typeof(Guid)) return true;
        return log && (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(string) && p.Name.EndsWith("TransactionId", StringComparison.Ordinal));
    }

    /// <summary>A package's own entity (ADR 0026): hidden from the semantic model, but its [VariesPerRun] fields are declared here.</summary>
    private static bool IsPackageEntity(IEntityType t) => t.FindAnnotation(PackageTables.PackageAnnotation) is not null;

    private static Entity? Preset(IEntityType t) => t.ClrType.Name switch
    {
        "IntegrationEventLogEntry" => new(new HashSet<string> { "EventId", "CreationTime", "TransactionId" },
            new Dictionary<string, IReadOnlyList<string>> { ["Content"] = ["$.Id", "$.CreationDate"] }, "EventTypeName"),
        "OutboxMessage" when t.ClrType.Namespace?.StartsWith("MassTransit", StringComparison.Ordinal) == true
            => new(new HashSet<string> { "MessageId", "SentTime", "EnqueueTime" }, new Dictionary<string, IReadOnlyList<string>>(), "MessageType"),
        _ => null,
    };

    /// <summary>
    /// The fields of a row the change inserts, as the diff shows them: volatile fields, the volatile Guids wherever they appear in
    /// the row, and the volatile JSON paths read "(set when applied)". Other rows are left as they are.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Mask(string entity, IReadOnlyDictionary<string, string?> after)
    {
        if (Of(entity) is not { } v) return after;
        var shown = new Dictionary<string, string?>(after, StringComparer.Ordinal);
        var guids = new List<string>();
        foreach (var f in v.Fields.Where(shown.ContainsKey))
        {
            if (shown[f] is { } value && Guid.TryParse(value, out _)) guids.Add(value);
            shown[f] = Placeholder;
        }
        foreach (var (f, paths) in v.JsonPaths)
            if (shown.GetValueOrDefault(f) is { } text) shown[f] = MaskJson(text, paths);
        foreach (var f in shown.Keys.ToList().Where(f => !v.Fields.Contains(f) && shown[f] is not null))
            foreach (var g in guids) shown[f] = shown[f]!.Replace(g, Placeholder, StringComparison.OrdinalIgnoreCase);
        return shown;
    }

    /// <summary>The values at simple member paths ($.A.B) of a JSON object read "(set when applied)"; text that is not JSON stays.</summary>
    internal static string MaskJson(string text, IReadOnlyList<string> paths)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); } catch (JsonException) { return text; }
        if (root is not JsonObject) return text;
        foreach (var path in paths)
        {
            var parts = path.Split('.').Skip(1).ToArray();
            JsonObject? at = (JsonObject)root;
            for (var i = 0; i < parts.Length - 1 && at is not null; i++) at = at[parts[i]] as JsonObject;
            if (at is not null && at.ContainsKey(parts[^1])) at[parts[^1]] = Placeholder;
        }
        return root.ToJsonString();
    }
}
