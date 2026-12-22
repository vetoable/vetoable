using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vetoable;

/// <summary>
/// What is wrong with a vetoable.json that could not be read, in a sentence for the person who wrote it: the file, the line, the key
/// and where it stands, and the nearest key Vetoable knows. Found by reading the text against the same classes the file is read into.
/// </summary>
internal static class VetoableJsonMistakes
{
    public static string Sentence(string json, string file, JsonException ex)
    {
        var line = ex.LineNumber is { } n ? $", line {n + 1}" : "";
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException)
        {
            return $"{file}{line}: this is not valid JSON (a missing comma, quote or bracket near that line). Nothing in the file was read.";
        }
        using (document)
        {
            // One finding, with its own line: the unknown key where it stands, or - when the reader stopped earlier in the file for
            // another reason - that value where the reader stopped. Never the line of one with the key of the other.
            if (Unknown(document.RootElement, typeof(VetoableJson), []) is { } found
                && (LineOf(json, found.Under, found.Key) is var keyLine && (keyLine is null || ex.LineNumber is null || keyLine <= ex.LineNumber + 1)))
            {
                var under = string.Join(".", found.Under);
                var where = under.Length == 0 ? "at the top of the file" : $"under \"{under}\"";
                var meant = Nearest(found.Key, found.Known) is { } near
                    ? $"Did you mean \"{near}\"?"
                    : $"The keys there are: {string.Join(", ", found.Known.Order(StringComparer.Ordinal))}.";
                return $"{file}{(keyLine is { } l ? $", line {l}" : "")}: \"{found.Key}\" {where} is not a key Vetoable knows. {meant} A misspelled key is an error, so that a rule is never ignored silently.";
            }
        }
        var at = string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? "" : $" at \"{ex.Path.TrimStart('$', '.')}\"";
        return $"{file}{line}: the value{at} is not of the kind its key takes (a text where true or false is expected, a list where an object is expected). See docs/reference/vetoable-json.md.";
    }

    /// <summary>The line (from 1) of the key <paramref name="key"/> in the object at <paramref name="under"/>: where the person wrote it.</summary>
    private static int? LineOf(string json, IReadOnlyList<string> under, string key)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var path = new List<string?>(); // the property each open object or array stands under; null for the root and for an array's items
        string? pending = null;
        try
        {
            while (reader.Read())
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        pending = reader.GetString();
                        if (pending == key && path.Skip(1).SequenceEqual(under))
                            return 1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n');
                        break;
                    case JsonTokenType.StartObject or JsonTokenType.StartArray: path.Add(pending); pending = null; break;
                    case JsonTokenType.EndObject or JsonTokenType.EndArray: path.RemoveAt(path.Count - 1); pending = null; break;
                    default: pending = null; break;
                }
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>The first key the classes do not have, with the path of the object it stands in and the keys that object takes.</summary>
    private static (string Key, IReadOnlyList<string> Under, IReadOnlyList<string> Known)? Unknown(JsonElement element, Type type, IReadOnlyList<string> path)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (element.ValueKind == JsonValueKind.Object && DictionaryValue(type) is { } valueType)
        {
            foreach (var entry in element.EnumerateObject()) // the app's own names (an entity, an action, an agent): any is allowed
                if (Unknown(entry.Value, valueType, [.. path, entry.Name]) is { } inside) return inside;
            return null;
        }
        if (element.ValueKind != JsonValueKind.Object || type.Assembly != typeof(VetoableJson).Assembly || type.IsEnum) return null;
        var known = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .ToDictionary(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p.PropertyType, StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
        {
            if (!known.TryGetValue(property.Name, out var propertyType)) return (property.Name, path, known.Keys.ToList());
            if (Unknown(property.Value, propertyType, [.. path, property.Name]) is { } inside) return inside;
        }
        return null;
    }

    private static Type? DictionaryValue(Type type) =>
        type.IsGenericType && typeof(IDictionary).IsAssignableFrom(type) && type.GetGenericArguments() is [var key, var value] && key == typeof(string) ? value : null;

    /// <summary>The known key closest to what was typed, when it is close enough to be the same word misspelled; else null.</summary>
    internal static string? Nearest(string typed, IEnumerable<string> known)
    {
        var best = known.Where(k => !k.StartsWith('$')).Select(k => (Key: k, Distance: Distance(typed.ToLowerInvariant(), k.ToLowerInvariant())))
            .OrderBy(x => x.Distance).ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault();
        return best.Key is not null && best.Distance <= Math.Max(2, typed.Length / 3) && best.Distance < Math.Max(typed.Length, best.Key.Length) ? best.Key : null;
    }

    /// <summary>Edits between two words; swapping two neighbouring letters counts as one.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }
}
