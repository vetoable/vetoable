using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Vetoable.Blazor.Tests;

/// <summary>
/// The public surface of every published library, pinned: each package's public types and their public and protected members are
/// compared with a committed list (tests/PublicSurface/&lt;package&gt;.txt). After the first publication a public name cannot
/// change without breaking an app, so a type or member becomes public, changes or disappears only together with its line in that
/// list, where a reviewer sees it. This project is the one that references all eight libraries.
/// To accept a change made on purpose: VETOABLE_UPDATE_PUBLIC_SURFACE=1 dotnet test tests/Vetoable.Blazor.Tests --filter PublicSurfaceTests
/// </summary>
public class PublicSurfaceTests
{
    public static readonly string[] Packages =
    [
        "Vetoable.Abstractions", "Vetoable.Core", "Vetoable.Mcp", "Vetoable.EntityFrameworkCore", "Vetoable.Agent",
        "Vetoable.AspNetCore", "Vetoable.Blazor", "Vetoable.Evidence",
    ];

    private const string UpdateVariable = "VETOABLE_UPDATE_PUBLIC_SURFACE";

    public static TheoryData<string> PackageNames() => new(Packages);

    private static string Repo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Vetoable.slnx not found above the test output.");
    }

    private static string BaselineFolder() => Path.Combine(Repo(), "tests", "PublicSurface");

    [Theory]
    [MemberData(nameof(PackageNames))]
    public void The_public_surface_of_a_package_is_the_committed_list(string package)
    {
        var actual = Describe(Assembly.Load(package));
        var file = Path.Combine(BaselineFolder(), package + ".txt");

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            // On CI the lists are only compared: a job that rewrote them would pass whatever the code says.
            Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")),
                $"{UpdateVariable} is set on CI. The lists are updated on a developer's machine and committed; CI only compares.");
            Directory.CreateDirectory(BaselineFolder());
            File.WriteAllText(file, string.Join("\n", actual) + "\n", new UTF8Encoding(false));
            return;
        }

        Assert.True(File.Exists(file), $"{file} is missing. Create it: {UpdateVariable}=1 dotnet test tests/Vetoable.Blazor.Tests --filter PublicSurfaceTests");
        var expected = File.ReadAllLines(file).Where(l => l.Length > 0).ToList();
        var difference = Difference(expected, actual);
        Assert.True(difference.Count == 0,
            $"The public surface of {package} is not what tests/PublicSurface/{package}.txt says ({difference.Count} lines differ).\n" +
            "  + is public in the code and not in the list;  - is in the list and no longer public in the code.\n\n" +
            string.Join("\n", difference) + "\n\n" +
            "A public name cannot change after publication without breaking an app. If the change is not meant, make the type or member internal again.\n" +
            $"If it is meant, update the list in the same pull request: {UpdateVariable}=1 dotnet test tests/Vetoable.Blazor.Tests --filter PublicSurfaceTests");
    }

    /// <summary>A package that is published and has no list would be unpinned; a list without a package is stale.</summary>
    [Fact]
    public void Every_packed_library_has_a_list_and_every_list_has_a_library()
    {
        var packed = Directory.GetDirectories(Path.Combine(Repo(), "src"))
            .SelectMany(d => Directory.GetFiles(d, "*.csproj"))
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Where(n => n is not ("Vetoable.Cli" or "Vetoable.Analyzers")) // a tool and an analyzer: no API an app compiles against
            .Order(StringComparer.Ordinal);
        Assert.Equal(packed, Packages.Order(StringComparer.Ordinal));

        var lists = Directory.GetFiles(BaselineFolder(), "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal);
        Assert.Equal(Packages.Order(StringComparer.Ordinal), lists);
    }

    /// <summary>The checker itself: a type or a member that appears, disappears or changes is named, with its type.</summary>
    [Fact]
    public void A_difference_names_what_was_added_and_what_was_removed()
    {
        string[] listed = ["class N.A", "    void M()", "class N.Gone", "    .ctor()", "sealed class N.G<T, U> where T : class", "    void Old()"];
        string[] inCode = ["class N.A", "    void M()", "    void New(int x)", "class N.B", "sealed class N.G<T, U> where T : class"];

        Assert.Equal(
            ["+ N.A :: void New(int x)", "+ class N.B", "- N.G<T, U> :: void Old()", "- N.Gone :: .ctor()", "- class N.Gone"],
            Difference(listed, inCode));
        Assert.Empty(Difference(listed, listed));
        Assert.Equal(["+ N.E :: A = 1", "+ N.Outer.Inner :: void M()", "+ enum N.E : byte [Flags]", "- enum N.E"],
            Difference(["enum N.E", "protected class N.Outer.Inner"], ["enum N.E : byte [Flags]", "    A = 1", "protected class N.Outer.Inner", "    void M()"]));
        Assert.Equal(["+ N.A :: const int Page = 100", "+ internals-visible-to Other.Product", "- N.A :: const int Page = 50"],
            Difference(["internals-visible-to N.Tests", "class N.A", "    const int Page = 50"], ["internals-visible-to N.Tests", "internals-visible-to Other.Product", "class N.A", "    const int Page = 100"]));
    }

    // ---- comparing ----

    /// <summary>Lines as "type header" or "type :: member", so a changed member is reported with the type it belongs to.</summary>
    private static List<string> Keys(IEnumerable<string> lines)
    {
        var keys = new List<string>();
        var type = "";
        foreach (var line in lines)
        {
            if (!line.StartsWith(' ')) { type = line; keys.Add(line); }
            else keys.Add(NameOf(type) + " :: " + line.Trim());
        }
        return keys;
    }

    private static readonly string[] Kinds = ["static class", "abstract class", "sealed class", "class", "readonly ref struct", "readonly struct", "ref struct", "struct", "interface", "enum", "delegate"];

    /// <summary>"sealed class N.A&lt;T, U&gt; : N.Base where T : class" gives "N.A&lt;T, U&gt;".</summary>
    private static string NameOf(string header)
    {
        var name = header.Split(" [")[0].Split(" where ")[0].Split(" : ")[0];
        if (name.StartsWith("protected ", StringComparison.Ordinal)) name = name["protected ".Length..];
        foreach (var kind in Kinds)
            if (name.StartsWith(kind + " ", StringComparison.Ordinal)) return name[(kind.Length + 1)..];
        return name;
    }

    private static List<string> Difference(IReadOnlyCollection<string> expected, IReadOnlyCollection<string> actual)
    {
        var listed = Keys(expected);
        var inCode = Keys(actual);
        var listedSet = listed.ToHashSet(StringComparer.Ordinal);
        var inCodeSet = inCode.ToHashSet(StringComparer.Ordinal);
        return inCode.Where(k => !listedSet.Contains(k)).Order(StringComparer.Ordinal).Select(k => "+ " + k)
            .Concat(listed.Where(k => !inCodeSet.Contains(k)).Order(StringComparer.Ordinal).Select(k => "- " + k))
            .ToList();
    }

    // ---- describing an assembly ----

    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static List<string> Describe(Assembly assembly)
    {
        // Who else reads this assembly's internals: a new name here widens what "internal" means, so it is on the list too.
        var lines = assembly.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName)
            .Order(StringComparer.Ordinal).Select(name => "internals-visible-to " + name).ToList();
        // A type that moved out keeps a forward here (ADR 0034): binaries built against the old home still load. Removing one breaks them.
        lines.AddRange(assembly.GetForwardedTypes().Select(t => $"forwarded-to {t.Assembly.GetName().Name} {TypeName(t)}").Order(StringComparer.Ordinal));
        var nullability = new NullabilityInfoContext(); // not thread-safe: one per assembly described
        foreach (var type in assembly.GetExportedTypes().SelectMany(WithProtectedNested).OrderBy(t => TypeName(t), StringComparer.Ordinal))
        {
            lines.Add(Header(type));
            lines.AddRange(Members(type, nullability).Order(StringComparer.Ordinal).Select(m => "    " + m));
        }
        return lines;
    }

    /// <summary>A protected nested type of a class that can be derived from is API for the deriving class; GetExportedTypes leaves it out.</summary>
    private static IEnumerable<Type> WithProtectedNested(Type type) =>
        new[] { type }.Concat(type.GetNestedTypes(BindingFlags.NonPublic).Where(n => n.IsNestedFamily || n.IsNestedFamORAssem).SelectMany(WithProtectedNested));

    /// <summary>
    /// The attributes that change what a caller may write or is told: " [Obsolete("...", error: true)] [EditorBrowsable(Never)]".
    /// Read as data, so an attribute type that is itself experimental or missing does not have to load.
    /// </summary>
    private static string Contract(IEnumerable<CustomAttributeData> attributes)
    {
        var parts = new List<string>();
        var all = attributes.ToList();
        // What the compiler itself puts on the constructor of a type with required members is its own wording, not our contract.
        var synthesized = all.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerFeatureRequiredAttribute");
        foreach (var a in all.Where(a => !(synthesized && a.AttributeType.FullName == "System.ObsoleteAttribute")))
        {
            var arguments = a.ConstructorArguments;
            switch (a.AttributeType.FullName)
            {
                case "System.ObsoleteAttribute":
                    var error = arguments.Count > 1 && arguments[1].Value is true;
                    parts.Add("[Obsolete(" + (arguments.Count > 0 ? Literal(arguments[0].Value) : "") + (error ? ", error: true" : "") + ")]");
                    break;
                case "System.ComponentModel.EditorBrowsableAttribute":
                    parts.Add($"[EditorBrowsable({(arguments.Count > 0 ? (System.ComponentModel.EditorBrowsableState)(int)arguments[0].Value! : System.ComponentModel.EditorBrowsableState.Always)})]");
                    break;
                case "System.FlagsAttribute":
                    parts.Add("[Flags]");
                    break;
                case "System.Diagnostics.CodeAnalysis.ExperimentalAttribute":
                    parts.Add($"[Experimental({Literal(arguments[0].Value)})]");
                    break;
                case "System.AttributeUsageAttribute":
                    var named = a.NamedArguments.OrderBy(n => n.MemberName, StringComparer.Ordinal).Select(n => $", {n.MemberName} = {Literal(n.TypedValue.Value)}");
                    parts.Add($"[AttributeUsage({((AttributeTargets)(int)arguments[0].Value!).ToString().Replace(", ", " | ")}{string.Concat(named)})]");
                    break;
            }
        }
        return parts.Count == 0 ? "" : " " + string.Join(" ", parts.Order(StringComparer.Ordinal));
    }

    private static string Header(Type type)
    {
        var kind = type.IsEnum ? "enum"
            : typeof(Delegate).IsAssignableFrom(type) ? "delegate"
            : type.IsInterface ? "interface"
            : type.IsValueType ? (type.GetCustomAttributesData().Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.IsReadOnlyAttribute") ? "readonly " : "") + (type.IsByRefLike ? "ref " : "") + "struct"
            : type is { IsAbstract: true, IsSealed: true } ? "static class"
            : type.IsAbstract ? "abstract class"
            : type.IsSealed ? "sealed class"
            : "class";
        if (type.IsNestedFamily || type.IsNestedFamORAssem) kind = "protected " + kind;
        var bases = new List<string>();
        if (type.IsEnum && Enum.GetUnderlyingType(type) != typeof(int)) bases.Add(TypeName(Enum.GetUnderlyingType(type)));
        if (type is { IsEnum: false, IsValueType: false, BaseType: { } parent } && parent != typeof(object) && !typeof(Delegate).IsAssignableFrom(type))
            bases.Add(TypeName(parent));
        if (!type.IsEnum && !typeof(Delegate).IsAssignableFrom(type))
        {
            // Only what this type adds: an interface of the base type or of another listed interface says nothing new.
            var inherited = (type.BaseType?.GetInterfaces() ?? []).Concat(type.GetInterfaces().SelectMany(i => i.GetInterfaces())).ToHashSet();
            bases.AddRange(type.GetInterfaces().Where(i => !inherited.Contains(i) && (i.IsPublic || i.IsNestedPublic)).Select(t => TypeName(t)).Order(StringComparer.Ordinal));
        }
        // A nested type repeats its outer type's parameters; only its own are said here.
        var own = type.IsGenericTypeDefinition ? type.GetGenericArguments().Skip(type.DeclaringType?.GetGenericArguments().Length ?? 0).ToArray() : [];
        return kind + " " + TypeName(type, variance: true) + (bases.Count > 0 ? " : " + string.Join(", ", bases) : "") + Constraints(own) + Contract(type.GetCustomAttributesData());
    }

    /// <summary>" where T : class, Ns.IThing, new()" for each parameter that has a constraint: a constraint decides which calls compile.</summary>
    private static string Constraints(IReadOnlyList<Type> parameters)
    {
        var text = new StringBuilder();
        foreach (var parameter in parameters)
        {
            var attributes = parameter.GenericParameterAttributes;
            var isStruct = attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
            var parts = new List<string>();
            if (attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint)) parts.Add("class");
            if (isStruct) parts.Add("struct");
            parts.AddRange(parameter.GetGenericParameterConstraints().Where(c => c != typeof(ValueType)).Select(t => TypeName(t)).Order(StringComparer.Ordinal));
            if (!isStruct && attributes.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint)) parts.Add("new()");
            if (parts.Count > 0) text.Append(" where ").Append(parameter.Name).Append(" : ").Append(string.Join(", ", parts));
        }
        return text.ToString();
    }

    private static IEnumerable<string> Members(Type type, NullabilityInfoContext nullability)
    {
        if (type.IsEnum)
        {
            // The raw constant in the enum's own underlying type: a ulong above long.MaxValue is a value like any other.
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                yield return $"{field.Name} = {Literal(field.GetRawConstantValue())}{Contract(field.GetCustomAttributesData())}";
            yield break;
        }
        if (typeof(Delegate).IsAssignableFrom(type))
        {
            var invoke = type.GetMethod("Invoke")!;
            yield return $"{TypeName(invoke.ReturnType, nullability.Create(invoke.ReturnParameter))} Invoke({Parameters(invoke, nullability)})";
            yield break;
        }

        foreach (var field in type.GetFields(Declared).Where(f => Visible(f.IsPublic, f.IsFamily, f.IsFamilyOrAssembly)))
        {
            // A constant is copied into the code that reads it, so its value is part of the surface, not only its name.
            var kind = field.IsLiteral ? "const " : (field.IsStatic ? "static " : "") + (field.IsInitOnly ? "readonly " : "");
            var value = field.IsLiteral ? " = " + Literal(field.GetRawConstantValue()) : "";
            yield return $"{Access(field.IsPublic)}{kind}{TypeName(field.FieldType, nullability.Create(field))} {field.Name}{value}{Contract(field.GetCustomAttributesData())}";
        }

        foreach (var constructor in type.GetConstructors(Declared).Where(c => !c.IsStatic && Visible(c.IsPublic, c.IsFamily, c.IsFamilyOrAssembly)))
            yield return Access(constructor.IsPublic) + $".ctor({Parameters(constructor, nullability)}){Contract(constructor.GetCustomAttributesData())}";

        foreach (var property in type.GetProperties(Declared))
        {
            var accessors = new[] { property.GetMethod, property.SetMethod }.Where(a => a is not null && Visible(a.IsPublic, a.IsFamily, a.IsFamilyOrAssembly)).ToList();
            if (accessors.Count == 0) continue;
            var first = accessors[0]!;
            var words = new StringBuilder();
            if (property.GetMethod is { } get && Visible(get.IsPublic, get.IsFamily, get.IsFamilyOrAssembly)) words.Append(Access(get.IsPublic)).Append("get; ");
            if (property.SetMethod is { } set && Visible(set.IsPublic, set.IsFamily, set.IsFamilyOrAssembly))
                words.Append(Access(set.IsPublic)).Append(set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ? "init; " : "set; ");
            var index = property.GetIndexParameters().Length > 0 ? $"[{string.Join(", ", property.GetIndexParameters().Select(p => Parameter(p, nullability)))}]" : "";
            var required = property.GetCustomAttribute<RequiredMemberAttribute>() is not null ? "required " : "";
            yield return $"{Modifiers(first, type)}{required}{TypeName(property.PropertyType, nullability.Create(property))} {property.Name}{index} {{ {words}}}{Contract(property.GetCustomAttributesData())}";
        }

        foreach (var @event in type.GetEvents(Declared).Where(e => e.AddMethod is { } add && Visible(add.IsPublic, add.IsFamily, add.IsFamilyOrAssembly)))
            yield return $"{Access(@event.AddMethod!.IsPublic)}{Modifiers(@event.AddMethod!, type)}event {TypeName(@event.EventHandlerType!, nullability.Create(@event))} {@event.Name}{Contract(@event.GetCustomAttributesData())}";

        foreach (var method in type.GetMethods(Declared).Where(m => Visible(m.IsPublic, m.IsFamily, m.IsFamilyOrAssembly)))
        {
            // Accessors are listed with their property or event. What the compiler writes for a record (Equals, ToString,
            // Deconstruct, the copy method) follows from the constructor and the properties, which are listed.
            if (method.IsSpecialName && !method.Name.StartsWith("op_", StringComparison.Ordinal)) continue;
            if (method.GetCustomAttribute<CompilerGeneratedAttribute>() is not null) continue;
            var generic = method.IsGenericMethodDefinition ? $"<{string.Join(", ", method.GetGenericArguments().Select(a => a.Name))}>" : "";
            yield return $"{Access(method.IsPublic)}{Modifiers(method, type)}{TypeName(method.ReturnType, nullability.Create(method.ReturnParameter))} {method.Name}{generic}({Parameters(method, nullability)}){Constraints(method.IsGenericMethodDefinition ? method.GetGenericArguments() : [])}{Contract(method.GetCustomAttributesData())}";
        }
    }

    private static bool Visible(bool isPublic, bool isFamily, bool isFamilyOrAssembly) => isPublic || isFamily || isFamilyOrAssembly;

    private static string Access(bool isPublic) => isPublic ? "" : "protected ";

    private static string Modifiers(MethodBase method, Type type) =>
        method.IsStatic ? "static "
        : type.IsInterface ? (method.IsAbstract ? "" : "default ")
        : method.IsAbstract ? "abstract "
        : method is { IsVirtual: true, IsFinal: false } ? (Overrides(method) ? "override " : "virtual ")
        : method is { IsVirtual: true, IsFinal: true } && Overrides(method) ? "sealed override " // a class deriving from this one can no longer override it
        : "";

    private static bool Overrides(MethodBase method) => method is MethodInfo info && info.GetBaseDefinition() != info;

    private static string Parameters(MethodBase method, NullabilityInfoContext nullability)
    {
        var parameters = method.GetParameters().Select(p => Parameter(p, nullability)).ToList();
        if (parameters.Count > 0 && method.GetCustomAttribute<ExtensionAttribute>() is not null) parameters[0] = "this " + parameters[0];
        return string.Join(", ", parameters);
    }

    private static string Parameter(ParameterInfo parameter, NullabilityInfoContext nullability)
    {
        var type = parameter.ParameterType;
        var annotations = nullability.Create(parameter);
        var prefix = "";
        if (type.IsByRef)
        {
            prefix = parameter.IsOut ? "out " : parameter.IsIn ? "in " : "ref ";
            type = type.GetElementType()!;
            annotations = annotations.ElementType ?? annotations;
        }
        if (parameter.GetCustomAttribute<ParamArrayAttribute>() is not null) prefix = "params " + prefix;
        return $"{prefix}{TypeName(type, annotations)} {parameter.Name}" + (parameter.HasDefaultValue ? " = " + Literal(parameter.RawDefaultValue) : "");
    }

    private static string Literal(object? value) => value switch
    {
        null => "default",
        string text => "\"" + text + "\"",
        Type type => "typeof(" + TypeName(type) + ")",
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "default",
    };

    /// <summary>
    /// The one gap of the nullable pin. For a type parameter that is not constrained to a class, a struct or a base type
    /// ("where T : notnull" included), reflection reports "T" and "T?" alike, so neither is marked: "T" is printed for both.
    /// </summary>
    private static bool Undecidable(Type parameter)
    {
        var attributes = parameter.GenericParameterAttributes;
        return !attributes.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint) && !attributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint)
            && parameter.GetGenericParameterConstraints().Length == 0;
    }

    private static readonly Dictionary<Type, string> Keywords = new()
    {
        [typeof(void)] = "void", [typeof(bool)] = "bool", [typeof(byte)] = "byte", [typeof(char)] = "char", [typeof(decimal)] = "decimal",
        [typeof(double)] = "double", [typeof(float)] = "float", [typeof(int)] = "int", [typeof(long)] = "long", [typeof(object)] = "object",
        [typeof(short)] = "short", [typeof(string)] = "string", [typeof(uint)] = "uint", [typeof(ulong)] = "ulong", [typeof(sbyte)] = "sbyte",
        [typeof(ushort)] = "ushort",
    };

    /// <summary>A type as C# writes it, with its namespace: Vetoable.ActionRegistry.RegisteredAction, System.Collections.Generic.IReadOnlyList&lt;string&gt;.</summary>
    /// <param name="annotations">The nullable annotations of the place the type is written in: "string?", "IReadOnlyList&lt;string?&gt;?". Null: a place that has none (a base type).</param>
    /// <param name="variance">For a type's own header: "in" and "out" on its parameters.</param>
    private static string TypeName(Type type, NullabilityInfo? annotations = null, bool variance = false)
    {
        // What a caller reads: may a null come out. For a place that is only written (a parameter, a set-only property) the two states are one.
        var mark = annotations is not null && !type.IsValueType && (annotations.ReadState == NullabilityState.Nullable || annotations.WriteState == NullabilityState.Nullable) ? "?" : "";
        if (Keywords.TryGetValue(type, out var keyword)) return keyword + mark;
        if (type.IsGenericParameter)
        {
            if (Undecidable(type)) mark = "";
            var direction = type.GenericParameterAttributes & GenericParameterAttributes.VarianceMask;
            return (variance && direction == GenericParameterAttributes.Covariant ? "out " : variance && direction == GenericParameterAttributes.Contravariant ? "in " : "") + type.Name + mark;
        }
        if (type.IsArray) return TypeName(type.GetElementType()!, annotations?.ElementType) + "[" + new string(',', type.GetArrayRank() - 1) + "]" + mark;
        if (type.IsByRef) return "ref " + TypeName(type.GetElementType()!, annotations?.ElementType);
        if (type.IsPointer) return TypeName(type.GetElementType()!) + "*";
        if (Nullable.GetUnderlyingType(type) is { } underlying) return TypeName(underlying, annotations?.GenericTypeArguments is { Length: 1 } inner ? inner[0] : null) + "?";

        // A nested generic type carries its outer type's arguments first; give each level its own.
        var arguments = type.GetGenericArguments();
        var chain = new List<Type>();
        for (var t = type; t is not null; t = t.DeclaringType) chain.Insert(0, t);
        var text = new StringBuilder(chain[0].Namespace is { Length: > 0 } ns ? ns + "." : "");
        var used = 0;
        for (var i = 0; i < chain.Count; i++)
        {
            var name = chain[i].Name;
            var tick = name.IndexOf('`');
            if (i > 0) text.Append('.');
            text.Append(tick < 0 ? name : name[..tick]);
            var arity = chain[i].GetGenericArguments().Length - used;
            if (arity > 0)
            {
                var from = used;
                text.Append('<').Append(string.Join(", ", arguments.Skip(used).Take(arity).Select((a, n) =>
                    TypeName(a, annotations?.GenericTypeArguments is { } inner && inner.Length == arguments.Length ? inner[from + n] : null, variance)))).Append('>');
                used += arity;
            }
        }
        return text.Append(mark).ToString();
    }
}
