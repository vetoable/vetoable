using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable;

/// <summary>Finds [AgentAction] methods, hashes their signatures (R9) and invokes them with JSON arguments.</summary>
public sealed class ActionRegistry : IActionCatalog
{
    private readonly Dictionary<string, RegisteredAction> _actions = new(StringComparer.Ordinal);

    public sealed record RegisteredAction(string Name, Type ServiceType, MethodInfo Method, string SignatureHash, AgentActionAttribute Attribute, string? PackageId = null, string? Right = null, string? ResourceArgument = null);

    public IReadOnlyCollection<RegisteredAction> Actions => _actions.Values;


    private readonly Dictionary<string, int?> _approvals = new(StringComparer.Ordinal);

    public ActionRegistry(IEnumerable<Type> serviceTypes, VetoableJson? json = null, IEnumerable<(Type Service, string PackageId)>? packageServices = null)
    {
        // Actions of packages (ADR 0026 point 6): each must start with its package id and declare its right.
        foreach (var (type, packageId) in packageServices ?? [])
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
        {
            var attr = method.GetCustomAttribute<AgentActionAttribute>();
            if (attr is null) continue;
            if (!typeof(Task).IsAssignableFrom(method.ReturnType))
                throw new InvalidOperationException($"{type.Name}.{method.Name}: [AgentAction] methods must return Task.");
            if (!attr.Name.StartsWith(packageId + ".", StringComparison.Ordinal))
                throw new InvalidOperationException($"Action '{attr.Name}' of package '{packageId}' must be named '{packageId}.<name>'.");
            var rightAttribute = method.GetCustomAttribute<ActionRightAttribute>();
            var right = rightAttribute?.Right
                ?? throw new InvalidOperationException($"Action '{attr.Name}' of package '{packageId}' needs [ActionRight(\"...\")]: the named right that decides who may propose and approve it.");
            if (!VetoablePackageRules.IsValidRight(right)) throw new InvalidOperationException($"Action '{attr.Name}': '{right}' is not a named right (like \"lessons.manage\").");
            var resource = rightAttribute!.ResourceArgument;
            if (resource is not null)
            {
                var parameter = method.GetParameters().FirstOrDefault(p => p.Name == resource)
                    ?? throw new InvalidOperationException($"Action '{attr.Name}': ResourceArgument '{resource}' is not a parameter of {type.Name}.{method.Name}.");
                if (!IsResourceType(parameter.ParameterType))
                    throw new InvalidOperationException($"Action '{attr.Name}': the resource argument '{resource}' must be a string, a Guid, an integer or an enum.");
            }
            if (!_actions.TryAdd(attr.Name, new RegisteredAction(attr.Name, type, method, Hash(type, method), attr, packageId, right, resource)))
                throw new InvalidOperationException($"Duplicate action name '{attr.Name}'.");
        }
        foreach (var type in serviceTypes)
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
        {
            var attr = method.GetCustomAttribute<AgentActionAttribute>();
            if (attr is null) continue;
            if (!typeof(Task).IsAssignableFrom(method.ReturnType))
                throw new InvalidOperationException($"{type.Name}.{method.Name}: [AgentAction] methods must return Task.");
            if (!_actions.TryAdd(attr.Name, new RegisteredAction(attr.Name, type, method, Hash(type, method), attr)))
                throw new InvalidOperationException($"Duplicate action name '{attr.Name}'.");
        }
        // vetoable.json (ADR 0011 §4): actions declared outside the client's classes, and facts about the ones with attributes.
        foreach (var (name, j) in json?.Actions ?? [])
        {
            if (j.Method is { } path)
            {
                if (_actions.ContainsKey(name)) throw new InvalidOperationException($"Action '{name}' is declared by an attribute and in vetoable.json. Say it in one place.");
                var (type, method) = VetoableJson.ResolveMethod(name, path);
                if (!typeof(Task).IsAssignableFrom(method.ReturnType))
                    throw new InvalidOperationException($"vetoable.json action '{name}': {type.Name}.{method.Name} must return Task.");
                _actions[name] = new RegisteredAction(name, type, method, Hash(type, method),
                    new AgentActionAttribute(name) { Description = j.Description, Label = j.Label, Undo = j.Undo, Category = j.Category ?? ActionCategory.Ordinary });
            }
            else if (_actions.TryGetValue(name, out var a))
            {
                var attr = a.Attribute;
                _actions[name] = a with
                {
                    Attribute = new AgentActionAttribute(name)
                    {
                        Description = VetoableJson.Merge($"Action '{name}' description", attr.Description, j.Description),
                        Label = VetoableJson.Merge($"Action '{name}' label", attr.Label, j.Label),
                        Undo = VetoableJson.Merge($"Action '{name}' undo", attr.Undo, j.Undo),
                        Category = VetoableJson.Merge($"Action '{name}' category",
                            attr.Category == ActionCategory.Ordinary ? (ActionCategory?)null : attr.Category, j.Category) ?? ActionCategory.Ordinary,
                    },
                };
            }
            else throw new InvalidOperationException($"vetoable.json names action '{name}', which no method declares. Give it a \"method\".");
        }
        foreach (var (name, j) in json?.Actions ?? []) // an argument the method does not have is a typo, found at startup
            if (_actions.TryGetValue(name, out var a) && j.Arguments.Keys.FirstOrDefault(k => a.Method.GetParameters().All(p => p.Name != k)) is { } unknown)
                throw new InvalidOperationException($"vetoable.json action '{name}': '{unknown}' is not a parameter of {a.Method.DeclaringType?.Name}.{a.Method.Name}.");
        foreach (var a in _actions.Values)
            _approvals[a.Name] = VetoableJson.Merge($"Action '{a.Name}' approvals",
                a.Method.GetCustomAttribute<RequiresApprovalAttribute>()?.Approvals, json?.Actions.GetValueOrDefault(a.Name)?.RequiresApproval);

        foreach (var a in _actions.Values.Where(a => a.Attribute.Undo is not null))
        {
            if (a.Attribute.Undo == RevertAction.Name) // its arguments would name the ChangeSet to invert (retro S3-3)
                throw new InvalidOperationException($"Action '{a.Name}' declares Undo = '{RevertAction.Name}'. Leave Undo out: the built-in revert is used when there is none.");
            if (!_actions.ContainsKey(a.Attribute.Undo!)) // ADR 0009 §2: a compensation that does not exist is found at startup
                throw new InvalidOperationException($"Action '{a.Name}' declares Undo = '{a.Attribute.Undo}', which is not a registered action.");
        }
    }

    /// <summary>Builds an ActionCall from arguments that are already JSON (a revert re-uses the original's arguments).</summary>
    public ActionCall CallJson(string actionName, string argumentsJson)
    {
        var a = _actions.GetValueOrDefault(actionName) ?? throw new VetoableException($"Unknown action '{actionName}'.");
        return new ActionCall(a.Name, a.SignatureHash, argumentsJson, a.Attribute.Category);
    }

    /// <summary>Whether this action belongs to a package: never an agent's tool, never an agent's suggestion (ADR 0026 point 6).</summary>
    public bool IsPackageAction(string actionName) => _actions.GetValueOrDefault(actionName)?.PackageId is not null;

    public string? UndoOf(string actionName) => _actions.GetValueOrDefault(actionName)?.Attribute.Undo;

    public ActionDefinition? Find(string actionName) => _actions.GetValueOrDefault(actionName) is { } a
        ? new ActionDefinition(a.Name, a.SignatureHash, a.Attribute.Category, ApprovalsOf(a.Name), a.PackageId, a.Right)
        : null;

    private static bool IsResourceType(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t == typeof(string) || t == typeof(Guid) || t.IsEnum || t == typeof(int) || t == typeof(long) || t == typeof(short);
    }

    public IReadOnlyList<ActionListing> List() => _actions.Values.OrderBy(a => a.Name, StringComparer.Ordinal)
        .Select(a => new ActionListing(a.Name, a.Attribute.Label, a.Attribute.Description, a.Attribute.Category, a.PackageId is not null, a.PackageId)).ToList();

    /// <summary>What the named right of a package action is about for this call (ADR 0026 point 19); null: it names an argument the call lacks.</summary>
    public string? ResourceOf(ActionCall call)
    {
        var a = _actions.GetValueOrDefault(call.ActionName);
        if (a?.ResourceArgument is not { } name) return call.ActionName;
        try
        {
            using var doc = JsonDocument.Parse(call.ArgumentsJson);
            if (!doc.RootElement.TryGetProperty(name, out var v)) return null;
            // One form whoever serialised the call: an enum is its name (a caller may have sent its number), a Guid its lower-case "D" text, a number its invariant digits.
            var type = Nullable.GetUnderlyingType(a.Method.GetParameters().First(p => p.Name == name).ParameterType) ?? a.Method.GetParameters().First(p => p.Name == name).ParameterType;
            if (v.ValueKind is JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Object or JsonValueKind.Array) return null;
            var value = v.Deserialize(type, ArgumentOptions);
            var text = value switch
            {
                null => null,
                string str => str,
                Enum e when Enum.IsDefined(e.GetType(), e) => e.ToString(),
                Enum => null, // a number that names no member
                Guid g => g.ToString("D"),
                IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>[RequiresApproval] or vetoable.json's requiresApproval (ADR 0011 §4).</summary>
    public int? ApprovalsOf(string actionName) => _approvals.GetValueOrDefault(actionName);

    public string? CurrentSignatureHash(string actionName) => _actions.GetValueOrDefault(actionName) is { } a ? a.SignatureHash : null;

    /// <summary>Builds an ActionCall from an anonymous object or dictionary of arguments.</summary>
    public ActionCall Call(string actionName, object arguments)
    {
        var a = _actions.GetValueOrDefault(actionName) ?? throw new VetoableException($"Unknown action '{actionName}'.");
        return new ActionCall(a.Name, a.SignatureHash, JsonSerializer.Serialize(arguments), a.Attribute.Category);
    }

    /// <summary>Arguments marked [RefersTo&lt;T&gt;]: the entity and the key value (ADR 0006).</summary>
    public IEnumerable<(Type Entity, string Key)> References(ActionCall call)
    {
        var a = _actions.GetValueOrDefault(call.ActionName);
        if (a is null) yield break;
        using var doc = JsonDocument.Parse(call.ArgumentsJson);
        foreach (var p in a.Method.GetParameters())
            if (p.GetCustomAttributes(true).OfType<IRefersTo>().FirstOrDefault() is { } r && doc.RootElement.TryGetProperty(p.Name!, out var v))
                yield return (r.Entity, v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText());
    }

    public async Task InvokeAsync(IServiceProvider services, ActionCall call, CancellationToken ct)
    {
        var a = _actions.GetValueOrDefault(call.ActionName) ?? throw new VetoableException($"Unknown action '{call.ActionName}'.");
        var target = ActivatorUtilities.GetServiceOrCreateInstance(services, a.ServiceType); // a vetoable.json action's class needs no registration
        using var doc = JsonDocument.Parse(call.ArgumentsJson);
        var args = a.Method.GetParameters().Select(p => Bind(p, doc.RootElement, ct)).ToArray();
        try
        {
            await (Task)a.Method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    /// <summary>
    /// An argument that is an object (a MediatR request, a command record) is written by agents and people in camelCase, as JSON is,
    /// and enums by name: <c>{"id":1,"priority":"High"}</c> binds to <c>Id</c> and <c>Priority</c>.
    /// </summary>
    internal static readonly JsonSerializerOptions ArgumentOptions = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static object? Bind(ParameterInfo p, JsonElement root, CancellationToken ct)
    {
        if (p.ParameterType == typeof(CancellationToken)) return ct;
        if (root.TryGetProperty(p.Name!, out var value)) return value.Deserialize(p.ParameterType, ArgumentOptions);
        if (p.HasDefaultValue) return p.DefaultValue;
        throw new VetoableException($"Missing argument '{p.Name}'.");
    }

    private static string Hash(Type type, MethodInfo m)
    {
        var sig = $"{type.FullName}.{m.Name}({string.Join(",", m.GetParameters().Select(p => $"{p.ParameterType.FullName} {p.Name}"))})->{m.ReturnType.FullName}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sig)));
    }
}
