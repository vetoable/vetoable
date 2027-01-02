using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vetoable;

/// <summary>
/// <c>vetoable.json</c> (ADR 0011 §4): everything the attributes say, said outside the client's classes. Attributes stay optional;
/// the same fact said differently in both places stops startup with both values named.
/// </summary>
public sealed class VetoableJson
{
    /// <summary>"$schema": lets an editor find schema/vetoable.schema.json for completion and checks; Vetoable ignores it.</summary>
    [JsonPropertyName("$schema")] public string? Schema { get; init; }
    public Dictionary<string, JsonEntity> Entities { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonAction> Actions { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonAgent> Agents { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Hosts actions may read from over HTTP during a run (ADR 0012).</summary>
    public List<string> HttpRead { get; init; } = new();

    public sealed class JsonEntity
    {
        public string? Description { get; init; }
        public bool? Hidden { get; init; }
        public bool? ReadOnly { get; init; }
        /// <summary>The string field that names a record for people (ADR 0019 §7).</summary>
        public string? DisplayField { get; init; }
        /// <summary>In an event-log or outbox table: the field holding the event's type (ADR 0021 §2).</summary>
        public string? EventType { get; init; }
        public Dictionary<string, JsonField> Fields { get; init; } = new(StringComparer.Ordinal);
        /// <summary>Where a suggestion came from (written by init; for people, ignored by Vetoable).</summary>
        public string? Source { get; init; }
    }

    public sealed class JsonField
    {
        public string? Description { get; init; }
        public bool? Hidden { get; init; }
        public bool? Sensitive { get; init; }
        public bool? ReadOnly { get; init; }
        /// <summary>"money" (ADR 0016 §5), like [Money] on the property.</summary>
        public string? Type { get; init; }
        public string? Currency { get; init; }
        /// <summary>vetoable.update_fields may change it (ADR 0019 §4), like [DirectEdit] on the property.</summary>
        public bool? DirectEdit { get; init; }
        /// <summary>A value new on every run on inserted rows (ADR 0021 §1).</summary>
        public bool? Volatile { get; init; }
        /// <summary>"time", "person" or "token": the app writes it on every save; not part of the approval (ADR 0028), like [Stamped] on the property.</summary>
        public string? Stamped { get; init; }
        /// <summary>JSON paths in this string field that are new on every run (ADR 0021 §1).</summary>
        public List<string>? VolatileJson { get; init; }
        public string? Source { get; init; }
    }

    /// <summary>A fact about one parameter of an action's method.</summary>
    public sealed class JsonArgument
    {
        public string? Type { get; init; }
        public string? Currency { get; init; }
    }

    public sealed class JsonAction
    {
        /// <summary>A method without [AgentAction]: "Namespace.Type.Method".</summary>
        public string? Method { get; init; }
        public string? Description { get; init; }
        /// <summary>The action in people's words ("Refund"), like [AgentAction(Label = ...)].</summary>
        public string? Label { get; init; }
        public Dictionary<string, JsonArgument> Arguments { get; init; } = new(StringComparer.Ordinal);
        public int? RequiresApproval { get; init; }
        public string? Undo { get; init; }
        public ActionCategory? Category { get; init; }
    }

    public sealed class JsonAgent
    {
        public List<string> Actions { get; init; } = new();
        public List<string>? Entities { get; init; }
        /// <summary>Its name for people ("Northwind Assistant", ADR 0016 §18).</summary>
        public string? Name { get; init; }
    }

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a typo is an error, not a silently ignored rule
    };

    public static VetoableJson Parse(string json) => Parse(json, "vetoable.json");

    /// <summary>
    /// Reads the file's text. What cannot be read is said as a sentence for the person who wrote the file - the file, the key that is
    /// not known, where it is and the key that was probably meant - and never as the serializer's own message about .NET types.
    /// </summary>
    internal static VetoableJson Parse(string json, string file)
    {
        try { return JsonSerializer.Deserialize<VetoableJson>(json, Options) ?? new VetoableJson(); }
        catch (JsonException ex)
        {
            throw new JsonException(VetoableJsonMistakes.Sentence(json, file, ex), ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
        }
    }

    public static VetoableJson? Load(string path) => File.Exists(path) ? Parse(File.ReadAllText(path), Path.GetFileName(path)) : null;

    public static string Write(VetoableJson json) => JsonSerializer.Serialize(json, new JsonSerializerOptions(Options)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    });

    /// <summary>
    /// The same file for a person to read: `vetoable init` writes vetoable.suggested.json with it, so a note says
    /// "the name 'Email' looks personal", not "\u0027Email\u0027". The relaxed encoder still escapes the quote, the backslash
    /// and control characters, so the text is JSON whatever a name holds; it leaves ', &lt;, &gt; and &amp; as they are, which only
    /// matters for JSON pasted into an HTML page. This file is a local one that a person and <see cref="Load"/> read.
    /// </summary>
    internal static string WriteForReading(VetoableJson json) => JsonSerializer.Serialize(json, new JsonSerializerOptions(Options)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public JsonEntity? Entity(string name) => Entities.GetValueOrDefault(name);
    public JsonField? Field(string entity, string field) => Entity(entity)?.Fields.GetValueOrDefault(field);

    /// <summary>One fact from both places: equal or one-sided is fine; different stops startup.</summary>
    internal static T? Merge<T>(string where, T? attribute, T? json)
    {
        if (attribute is not null && json is not null && !EqualityComparer<T>.Default.Equals(attribute, json))
            throw new InvalidOperationException($"{where}: the attribute says '{attribute}', vetoable.json says '{json}'. Say it in one place.");
        return attribute ?? json;
    }

    /// <summary>
    /// Money said by [Money] and/or in vetoable.json (ADR 0016 §5): "money" is the one type; a currency only on money; the same
    /// fact said differently in both places stops startup.
    /// </summary>
    internal static (bool Money, string? Currency) Money(string where, MoneyAttribute? attribute, string? jsonType, string? jsonCurrency)
    {
        if (jsonType is not null && jsonType != "money") throw new InvalidOperationException($"{where}: type '{jsonType}' is not known; the one type is \"money\".");
        var money = Flag($"{where} money", attribute is not null, jsonType is null ? null : true);
        var currency = Merge($"{where} currency", attribute?.Currency, jsonCurrency);
        if (currency is not null && !money) throw new InvalidOperationException($"{where}: a currency is set, but it is not money. Add \"type\": \"money\".");
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            throw new InvalidOperationException($"{where}: currency '{currency}' is not an ISO 4217 code such as \"USD\".");
        return (money, currency);
    }

    /// <summary>A presence attribute ([Sensitive]) merged with a JSON flag: absent attribute means "not said".</summary>
    internal static bool Flag(string where, bool attribute, bool? json) => Merge(where, attribute ? true : (bool?)null, json) ?? false;

    private static readonly HashSet<string> Product = new(StringComparer.Ordinal)
        { "Vetoable.Evidence", "Vetoable.Abstractions", "Vetoable.Core", "Vetoable.EntityFrameworkCore", "Vetoable.Mcp", "Vetoable.Agent", "Vetoable.AspNetCore", "Vetoable.Blazor" };

    /// <summary>Vetoable itself and the framework: their methods were not written to run at every proposal.</summary>
    private static bool NotTheApps(Assembly a) => a.GetName().Name is { } n
        && (Product.Contains(n) || n is "mscorlib" or "netstandard" || n.StartsWith("System", StringComparison.Ordinal) || n.StartsWith("Microsoft.", StringComparison.Ordinal));

    /// <summary>"Namespace.Type.Method" in the loaded assemblies.</summary>
    internal static (Type Type, MethodInfo Method) ResolveMethod(string action, string path)
    {
        var dot = path.LastIndexOf('.');
        if (dot <= 0) throw new InvalidOperationException($"vetoable.json action '{action}': method '{path}' must be 'Namespace.Type.Method'.");
        var typeName = path[..dot];
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(typeName)).FirstOrDefault(t => t is not null)
                   ?? throw new InvalidOperationException($"vetoable.json action '{action}': type '{typeName}' was not found.");
        if (NotTheApps(type.Assembly))
            throw new InvalidOperationException($"vetoable.json action '{action}': '{path}' is not a method of the app; name one of your own classes.");
        var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(m => m.Name == path[(dot + 1)..]).ToList();
        return methods.Count == 1
            ? (type, methods[0])
            : throw new InvalidOperationException($"vetoable.json action '{action}': '{path}' names {methods.Count} methods; it must name one.");
    }
}
