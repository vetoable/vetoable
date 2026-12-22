using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Reads /// summary comments from the assembly's XML documentation file (GenerateDocumentationFile=true),
/// so developers describe the domain once, in the code. [Describe] wins when both exist.
/// </summary>
internal static partial class XmlDocs
{
    private static readonly ConcurrentDictionary<Assembly, IReadOnlyDictionary<string, string>> Cache = new();

    public static string? Of(Type t) => Find(t.Assembly, $"T:{Name(t)}");
    public static string? Of(PropertyInfo p) => Find(p.DeclaringType!.Assembly, $"P:{Name(p.DeclaringType!)}.{p.Name}");
    public static string? Of(MethodInfo m) => Find(m.DeclaringType!.Assembly, $"M:{Name(m.DeclaringType!)}.{m.Name}", prefix: true);

    public static string? Of(ParameterInfo p)
    {
        if (p.Member is not MethodInfo m) return null;
        var method = $"M:{Name(m.DeclaringType!)}.{m.Name}";
        var suffix = $"#{p.Name}";
        var key = Load(m.DeclaringType!.Assembly).FirstOrDefault(kv => kv.Key.EndsWith(suffix, StringComparison.Ordinal)
            && (kv.Key.StartsWith(method + "(", StringComparison.Ordinal) || kv.Key == method + suffix));
        return key.Value;
    }

    private static string Name(Type t) => (t.FullName ?? t.Name).Replace('+', '.');

    private static string? Find(Assembly a, string id, bool prefix = false)
    {
        var docs = Load(a);
        if (docs.TryGetValue(id, out var exact)) return exact;
        if (!prefix) return null;
        var key = docs.Keys.FirstOrDefault(k => !k.Contains('#') && k.StartsWith(id + "(", StringComparison.Ordinal));
        return key is null ? null : docs[key];
    }

    private static IReadOnlyDictionary<string, string> Load(Assembly a) => Cache.GetOrAdd(a, static asm =>
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = string.IsNullOrEmpty(asm.Location) ? null : Path.ChangeExtension(asm.Location, ".xml");
        if (path is null || !File.Exists(path)) return result;
        foreach (var member in XDocument.Load(path).Descendants("member"))
        {
            var id = member.Attribute("name")?.Value;
            if (id is null) continue;
            if (Clean(member.Element("summary")) is { } summary) result[id] = summary;
            foreach (var param in member.Elements("param"))
                if (param.Attribute("name")?.Value is { } pn && Clean(param) is { } pt) result[$"{id}#{pn}"] = pt;
        }
        return result;
    });

    private static string? Clean(XElement? e)
    {
        if (e is null) return null;
        var text = string.Concat(e.Nodes().Select(n => n is XElement x ? (x.Attribute("cref")?.Value.Split('.').Last() ?? x.Value) : n.ToString()));
        text = Spaces().Replace(text, " ").Trim();
        return text.Length == 0 ? null : text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
