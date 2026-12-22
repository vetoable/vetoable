using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// Checks a real response body against a schema of the contract: no property the document does not declare, every required
/// property present, nulls only where the type allows them, enum values and uuid/date-time formats (ADR 0015 §1).
/// </summary>
public static class SchemaCheck
{
    public static List<string> Errors(OpenApiDocument doc, JsonNode schema, JsonElement value, string at = "$")
    {
        var errors = new List<string>();
        Check(doc, schema, value, at, errors);
        return errors;
    }

    private static void Check(OpenApiDocument doc, JsonNode schema, JsonElement value, string at, List<string> errors)
    {
        schema = doc.Resolve(schema);
        if ((schema["oneOf"] ?? schema["anyOf"]) is JsonArray branches)
        {
            if (!branches.Any(b => Errors(doc, b!, value, at).Count == 0)) errors.Add($"{at}: matches no branch");
            return;
        }
        var types = OpenApiDocument.Types(schema).ToList();
        if (types.Count == 0 && schema["properties"] is not null) types.Add("object");
        if (types.Count == 0) return; // any
        var kind = Kind(value);
        if (!types.Contains(kind) && !(kind == "integer" && types.Contains("number")))
        {
            errors.Add($"{at}: {kind} where the document says {string.Join("|", types)}");
            return;
        }
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var s = value.GetString()!;
                if (schema["enum"] is JsonArray e && e.All(v => v!.GetValue<string>() != s)) errors.Add($"{at}: '{s}' is not in the enum");
                if (schema["format"]?.GetValue<string>() == "uuid" && !Guid.TryParse(s, out _)) errors.Add($"{at}: '{s}' is not a uuid");
                if (schema["format"]?.GetValue<string>() == "date-time" && !DateTimeOffset.TryParse(s, out _)) errors.Add($"{at}: '{s}' is not a date-time");
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in value.EnumerateArray()) Check(doc, schema["items"] ?? new JsonObject(), item, $"{at}[{i++}]", errors);
                break;
            case JsonValueKind.Object:
                var declared = schema["properties"]?.AsObject();
                if (declared is null) break; // a free object
                foreach (var p in value.EnumerateObject())
                    if (declared[p.Name] is { } ps) Check(doc, ps, p.Value, $"{at}.{p.Name}", errors);
                    else errors.Add($"{at}.{p.Name}: not in the document");
                foreach (var r in schema["required"]?.AsArray() ?? [])
                    if (!value.TryGetProperty(r!.GetValue<string>(), out _)) errors.Add($"{at}.{r}: required but missing");
                break;
        }
    }

    private static string Kind(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null => "null",
        JsonValueKind.String => "string",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Number => v.TryGetInt64(out _) ? "integer" : "number",
        JsonValueKind.Array => "array",
        _ => "object",
    };
}
