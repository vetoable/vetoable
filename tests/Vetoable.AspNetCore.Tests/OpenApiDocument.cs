using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// Reads an OpenAPI document as JSON and reduces it to what the contract promises (ADR 0015 §1): operations with their path and
/// query parameters, request body, status codes and schema shapes; schemas with property names and JSON types.
/// </summary>
public sealed class OpenApiDocument(JsonNode root)
{
    public static readonly string[] Methods = ["get", "post", "put", "patch", "delete"];

    public JsonNode Root => root;

    public static OpenApiDocument Load(string json) => new(JsonNode.Parse(json)!);

    public static OpenApiDocument Contract() =>
        Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "openapi", "vetoable.json")));

    /// <summary>Follows "#/a/b/c" references inside this document.</summary>
    public JsonNode Resolve(JsonNode node)
    {
        while (node is JsonObject o && o["$ref"]?.GetValue<string>() is { } r && r.StartsWith("#/"))
            node = r[2..].Split('/').Aggregate((JsonNode)root, (n, part) => n[part] ?? throw new KeyNotFoundException(r));
        return node;
    }

    /// <summary>"POST /vetoable/changesets/{id}/approve" → the operation.</summary>
    public IReadOnlyDictionary<string, JsonNode> Operations()
    {
        var ops = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var (path, item) in root["paths"]!.AsObject())
            foreach (var m in Methods)
                if (item![m] is { } op) ops[$"{m.ToUpperInvariant()} {path}"] = op;
        return ops;
    }

    /// <summary>What the contract test compares for one operation, as lines.</summary>
    public IEnumerable<string> Describe(JsonNode op)
    {
        foreach (var p in (op["parameters"]?.AsArray() ?? []).Select(p => Resolve(p!)))
            if (p["in"]!.GetValue<string>() is "path" or "query")
                yield return $"param {p["in"]} {p["name"]} required={p["required"]?.GetValue<bool>() ?? false} {Shape(p["schema"])}";
        if (op["requestBody"] is { } body)
        {
            body = Resolve(body);
            yield return $"body required={body["required"]?.GetValue<bool>() ?? false} {Content(body)}";
        }
        foreach (var (status, response) in op["responses"]!.AsObject())
            yield return $"{status} {Content(Resolve(response!))}";
    }

    private string Content(JsonNode withContent) =>
        withContent["content"] is JsonObject c
            ? string.Join(" | ", c.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: {Shape(kv.Value?["schema"])}"))
            : "(no content)";

    /// <summary>A schema reduced to its JSON type: "#Name" for a named schema, "array of ...", "string", "any" ...</summary>
    public string Shape(JsonNode? schema)
    {
        if (schema is null) return "none";
        if (schema["$ref"]?.GetValue<string>() is { } r)
            return Free(Resolve(schema)) ? "any" : "#" + r[(r.LastIndexOf('/') + 1)..]; // JsonElement: any JSON
        foreach (var combinator in new[] { "oneOf", "anyOf", "allOf" })
            if (schema[combinator] is JsonArray branches)
                return string.Join("|", branches.Select(Shape).Where(s => s != "null").Distinct());
        if (Types(schema).ToList() is ["null"]) return "null";
        var type = Types(schema).FirstOrDefault(t => t != "null");
        if (type == "array") return "array of " + Shape(schema["items"]);
        if (type is null && schema["enum"] is JsonArray e && e.All(v => v?.GetValueKind() == JsonValueKind.String)) return "string";
        return type ?? (schema["properties"] is not null ? "object" : "any");
    }

    private static bool Free(JsonNode schema) => schema is JsonObject o && !o.Any(kv => kv.Key is "type" or "properties" or "enum" or "items" or "$ref" or "oneOf" or "anyOf" or "allOf");

    public static IEnumerable<string> Types(JsonNode schema) => schema["type"] switch
    {
        JsonArray a => a.Select(t => t!.GetValue<string>()),
        JsonValue v => [v.GetValue<string>()],
        _ => [],
    };

    /// <summary>
    /// A named schema as lines: its JSON type and "name: shape" per property. Not "required": the generator reads it from
    /// constructors (what input needs), the document says what every answer has; the response check holds that one.
    /// </summary>
    public IEnumerable<string> DescribeSchema(string name)
    {
        if (root["components"]?["schemas"]?[name] is not { } schema) yield break;
        yield return "type " + Shape(schema);
        foreach (var (property, s) in (schema["properties"]?.AsObject() ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            yield return $"{property}: {Shape(s)}";
    }

    /// <summary>Every named schema the operations use, and the ones those use.</summary>
    public IReadOnlyCollection<string> UsedSchemas()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var queue = new Queue<JsonNode>(Operations().Values);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is JsonObject o)
            {
                if (o["$ref"]?.GetValue<string>() is { } r)
                {
                    if (r.StartsWith("#/components/schemas/") && !Free(Resolve(o)) && found.Add(r[(r.LastIndexOf('/') + 1)..])) queue.Enqueue(Resolve(o));
                    else if (!r.StartsWith("#/components/schemas/")) queue.Enqueue(Resolve(o));
                }
                foreach (var (_, v) in o) if (v is not null) queue.Enqueue(v);
            }
            else if (node is JsonArray a) foreach (var v in a) if (v is not null) queue.Enqueue(v);
        }
        return found;
    }
}
