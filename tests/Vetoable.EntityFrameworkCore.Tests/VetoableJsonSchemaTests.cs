using System.Reflection;
using System.Text.Json;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// schema/vetoable.schema.json is what editors check vetoable.json against. It must say exactly what the parser accepts:
/// a property the parser reads but the schema lacks is a red squiggle on a valid file; the opposite is a typo the editor accepts
/// and startup refuses.
/// </summary>
public class VetoableJsonSchemaTests
{
    private static readonly JsonElement Schema = Load();

    private static JsonElement Load()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "schema", "vetoable.schema.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "schema", "vetoable.schema.json"))).RootElement.Clone();
    }

    private static string[] SchemaProps(JsonElement node) => node.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();

    private static string[] ParserProps(Type t) => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name))
        .Order().ToArray();

    [Theory]
    [InlineData(null, typeof(VetoableJson))]
    [InlineData("entity", typeof(VetoableJson.JsonEntity))]
    [InlineData("field", typeof(VetoableJson.JsonField))]
    [InlineData("action", typeof(VetoableJson.JsonAction))]
    [InlineData("argument", typeof(VetoableJson.JsonArgument))]
    [InlineData("agent", typeof(VetoableJson.JsonAgent))]
    public void The_schema_names_exactly_the_properties_the_parser_reads(string? def, Type type)
    {
        var node = def is null ? Schema : Schema.GetProperty("$defs").GetProperty(def);
        Assert.Equal(ParserProps(type), SchemaProps(node));
        Assert.False(node.GetProperty("additionalProperties").GetBoolean()); // typos are errors in the editor as at startup
    }

    [Fact]
    public void Categories_in_the_schema_are_the_enum()
    {
        var listed = Schema.GetProperty("$defs").GetProperty("action").GetProperty("properties").GetProperty("category")
            .GetProperty("enum").EnumerateArray().Select(e => e.GetString()).Order();
        Assert.Equal(Enum.GetNames<ActionCategory>().Order(), listed);
    }

    [Fact]
    public void A_file_that_names_the_schema_still_parses()
    {
        var json = VetoableJson.Parse("""{ "$schema": "https://vetoable.dev/schema/vetoable.schema.json", "httpRead": ["rates.example.com"] }""");
        Assert.Equal(["rates.example.com"], json.HttpRead);
    }
}
