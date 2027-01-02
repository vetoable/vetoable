#if NET
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vetoable.Evidence.Tests;

/// <summary>
/// ADR 0034 §2: the two builds side by side. The net10.0 build (the one Vetoable.Core uses) is loaded into a load context of its
/// own, and both are given the same random inputs: diffs with every kind of awkward text, audit drafts, values of every type of the
/// closed set, whole suggestions. Every fingerprint, canonical text, record digest, audit hash, value text, event and stored JSON
/// must come out byte for byte the same.
/// </summary>
public class SameAsModernTests
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private static readonly Lazy<Assembly> Modern = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "modern", "Vetoable.Evidence.dll");
        var assembly = new AssemblyLoadContext("modern-evidence").LoadFromAssemblyPath(path);
        Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName);
        return assembly;
    });

    /// <summary>
    /// The same object in the net10.0 build, field by field (both builds come from one source, so the fields have the same names). Not
    /// through JSON: a JSON writer turns a lone surrogate into U+FFFD, and the inputs must be the same down to the last char.
    /// </summary>
    private static object InModern<T>(T value) where T : notnull => Copy(value, Modern.Value.GetType(typeof(T).FullName!, throwOnError: true)!)!;

    private static object? Copy(object? value, Type target)
    {
        if (value is null) return null;
        var type = value.GetType();
        if (type.IsEnum && type.Assembly == BuildUnderTest.Assembly) return Enum.ToObject(target, value);
        if (value is System.Collections.IEnumerable items and not string && (type.IsArray || type.IsGenericType)
            && (type.GetElementType() ?? type.GetGenericArguments()[0]).Assembly == BuildUnderTest.Assembly)
        {
            var element = target.IsArray ? target.GetElementType()! : target.GetGenericArguments()[0];
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
            foreach (var item in items) list.Add(Copy(item, element));
            return list;
        }
        if (type.Assembly != BuildUnderTest.Assembly) return value; // text, numbers, times, lists of text: shared by both
        var copy = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(target);
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var field in type.GetFields(Fields))
        {
            var into = target.GetField(field.Name, Fields)!;
            into.SetValue(copy, Copy(field.GetValue(value), into.FieldType));
        }
        return copy;
    }

    private static object? Call(string type, string method, params object?[] args) =>
        Modern.Value.GetType("Vetoable." + type, throwOnError: true)!.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == method && m.GetParameters().Length == args.Length && m.GetParameters().Zip(args).All(p => p.Second is null || p.First.ParameterType.IsInstanceOfType(p.Second)))
            .Invoke(null, args);

    [Fact]
    public void Fingerprints_canonical_texts_and_record_digests_are_the_same_for_random_diffs()
    {
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var diff = RandomInputs.Diff(random);
            var modern = InModern(diff);
            Assert.Equal(Call("DiffFingerprint", "Canonical", modern), DiffFingerprint.Canonical(diff));
            Assert.Equal(Call("DiffFingerprint", "Compute", modern), DiffFingerprint.Compute(diff));
            Assert.Equal(Call("DiffFingerprint", "Compute", modern, 1), DiffFingerprint.Compute(diff, 1));
            Assert.Equal(Call("DiffFingerprint", "RecordCanonical", modern), DiffFingerprint.RecordCanonical(diff));
            Assert.Equal(Call("DiffFingerprint", "RecordOf", modern), DiffFingerprint.RecordOf(diff));
        }
    }

    [Fact]
    public void Audit_hashes_are_the_same_for_random_entries()
    {
        var random = new Random(2);
        for (var i = 0; i < 2000; i++)
        {
            var draft = RandomInputs.Draft(random);
            var (prev, seq) = (RandomInputs.Hex(random), (long)random.Next(1, int.MaxValue) * random.Next(1, 1000));
            var modern = InModern(draft);
            foreach (var version in new[] { 1, 2 })
            {
                Assert.Equal(Call("AuditChain", "HashedText", version, prev, seq, modern), AuditChain.HashedText(version, prev, seq, draft));
                Assert.Equal(Call("AuditChain", "Hash", version, prev, seq, modern), AuditChain.Hash(version, prev, seq, draft));
            }
        }
    }

    [Fact]
    public void Value_texts_are_the_same_for_random_values_of_every_type()
    {
        var random = new Random(3);
        for (var i = 0; i < 20_000; i++)
        {
            var value = RandomInputs.Value(random);
            Assert.Equal(Call("DiffValueText", "Format", value), DiffValueText.Format(value));
        }
    }

    [Fact]
    public void Events_and_the_stored_json_of_random_suggestions_are_the_same()
    {
        var random = new Random(4);
        for (var i = 0; i < 500; i++)
        {
            var cs = RandomInputs.Suggestion(random);
            var draft = RandomInputs.Draft(random) with { ChangeSetId = cs.Id };
            var (modernCs, modernDraft) = (InModern(cs), InModern(draft));
            Assert.Equal(JsonSerializer.Serialize(modernCs, modernCs.GetType(), Json), JsonSerializer.Serialize(cs, Json));
            var modernEvent = Call("ChangeSetEvent", "For", modernCs, modernDraft)!;
            Assert.Equal(modernEvent.GetType().GetMethod("ToCloudEvent")!.Invoke(modernEvent, null), ChangeSetEvent.For(cs, draft).ToCloudEvent());
            var records = ((System.Collections.IEnumerable)Call("RecordRef", "Of", modernCs)!).Cast<object>().Select(r => r.ToString());
            Assert.Equal(records, RecordRef.Of(cs).Select(r => r.ToString()));
        }
    }

    [Fact]
    public async Task The_writer_writes_the_same_rows_in_both_builds()
    {
        using var ours = WriterTests.Database();
        using var theirs = WriterTests.Database();
        var writerType = Modern.Value.GetType("Vetoable.EvidenceTableWriter", throwOnError: true)!;
        var modern = Activator.CreateInstance(writerType, Enum.ToObject(Modern.Value.GetType("Vetoable.VetoableSqlDialect")!, (int)VetoableSqlDialect.Sqlite))!;
        var writer = new EvidenceTableWriter(VetoableSqlDialect.Sqlite);
        foreach (var (cs, expected, audit) in WriterTests.Writes())
        {
            var events = new[] { ChangeSetEvent.For(cs, audit) };
            using (var t = ours.BeginTransaction())
            {
                if (expected is { } v) Assert.True(await writer.TryUpdateAsync(ours, t, cs, v, audit, events));
                else await writer.InsertAsync(ours, t, cs, audit, events);
                t.Commit();
            }
            using (var t = theirs.BeginTransaction())
            {
                var args = new List<object?> { theirs, t, InModern(cs) };
                if (expected is { } v) args.Add(v);
                args.AddRange([InModern(audit), Copy(events, typeof(IReadOnlyList<>).MakeGenericType(Modern.Value.GetType("Vetoable.ChangeSetEvent")!)), CancellationToken.None]);
                var task = (Task)writerType.GetMethod(expected is null ? "InsertAsync" : "TryUpdateAsync")!.Invoke(modern, args.ToArray())!;
                await task;
                t.Commit();
            }
        }
        Assert.Equal(WriterTests.Dump(ours), WriterTests.Dump(theirs));
    }
}
#endif
