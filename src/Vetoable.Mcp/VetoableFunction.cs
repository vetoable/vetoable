using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Vetoable.Mcp;

/// <summary>An AIFunction with an explicit JSON schema: the same tool object serves MCP clients and the built-in agent.</summary>
public sealed class VetoableFunction(
    string name,
    string description,
    JsonElement schema,
    Func<AIFunctionArguments, CancellationToken, Task<object?>> handler) : AIFunction
{
    public override string Name => name;
    public override string Description => description;
    public override JsonElement JsonSchema => schema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        try { return JsonSerializer.SerializeToElement(await handler(arguments, cancellationToken), AgentJson); } // one shape for agents: camelCase JSON
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // A refusal is an answer; internals never reach the agent. They reach the log, always: the agent is told only "The
            // action failed. People can see the details in the log.", and that sentence must be true.
            var answer = AgentView.SafeError(ex);
            if (answer == AgentView.GenericError)
                Log?.LogError(ex, "The tool {Tool} failed with {Type}. The agent was told only that it failed.", name, ex.GetType().Name);
            else
                Log?.LogInformation(ex, "The tool {Tool} refused the call ({Type}); the agent was told why.", name, ex.GetType().Name);
            return JsonSerializer.SerializeToElement(Refused(answer), AgentJson);
        }
    }

    /// <summary>
    /// Set by the MCP tool around one call (McpRegistration): a refusal or an error marks it, and the MCP result gets
    /// <c>isError</c>. Nobody else sets it, so the built-in agent's calls are as they were; the words of the answer are the same.
    /// </summary>
    internal static readonly AsyncLocal<CallOutcome?> Outcome = new();

    internal sealed class CallOutcome { public bool IsError { get; set; } }

    /// <summary>The answer that says no: <c>{"error": "..."}</c>, marked as an error for the MCP result.</summary>
    internal static object Refused(string words)
    {
        if (Outcome.Value is { } outcome) outcome.IsError = true;
        return new { error = words };
    }

    /// <summary>The log category of failed tool calls (docs/questions/mcp-server-for-ef-core-app-with-approval.md names it).</summary>
    internal const string LogCategory = "Vetoable.Tools";

    /// <summary>Where a failed call is written; the toolset sets it from the app's logging.</summary>
    internal ILogger? Log { get; set; }

    /// <summary>
    /// camelCase JSON with enums by name ("kind": "Modified"), as describe_model and the HTTP API say them. The same options read
    /// an action's arguments (ActionRegistry.ArgumentOptions), which is what the check of their shape relies on.
    /// </summary>
    internal static readonly JsonSerializerOptions AgentJson = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static JsonElement Schema(IEnumerable<(string Name, string Type, string? Description, bool Required)> properties) => Schema(properties, null);

    /// <summary><paramref name="items"/>: the schema of the items of an array property, by the property's name.</summary>
    internal static JsonElement Schema(IEnumerable<(string Name, string Type, string? Description, bool Required)> properties, IReadOnlyDictionary<string, object>? items)
    {
        var props = properties.ToList();
        var doc = new Dictionary<string, object?>
        {
            ["type"] = "object",
            ["properties"] = props.ToDictionary(p => p.Name, p =>
            {
                var property = new Dictionary<string, object?> { ["type"] = p.Type };
                if (p.Description is not null) property["description"] = p.Description;
                if (items is not null && items.TryGetValue(p.Name, out var item)) property["items"] = item;
                return (object)property;
            }),
            ["required"] = props.Where(p => p.Required).Select(p => p.Name).ToArray(),
        };
        return JsonSerializer.SerializeToElement(doc);
    }

    public static string JsonType(SemanticType t) => t switch
    {
        SemanticType.Integer => "integer",
        SemanticType.Decimal => "number",
        SemanticType.Boolean => "boolean",
        SemanticType.Other => "object",
        _ => "string",
    };
}
