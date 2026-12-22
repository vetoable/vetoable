using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// `vetoable init` (ADR 0011 §5, T9.8): suggestions from the app's own model, written into vetoable.suggested.json only, each with
/// its source. Never changes vetoable.json (the file the app reads); never touches the client's classes.
/// </summary>
internal static class VetoableInit
{
    public const string Variable = "VETOABLE_INIT";

    private static readonly (string Part, string Kind, string Why)[] Rules =
    [
        ("password", "hidden", "a secret"), ("secret", "hidden", "a secret"), ("token", "hidden", "a secret"), ("apikey", "hidden", "a secret"),
        ("salt", "hidden", "a secret"), ("securitystamp", "hidden", "a secret"),
        ("email", "sensitive", "personal"), ("phone", "sensitive", "personal"), ("mobile", "sensitive", "personal"), ("ssn", "sensitive", "personal"),
        ("passport", "sensitive", "personal"), ("iban", "sensitive", "personal"), ("accountnumber", "sensitive", "personal"),
        ("cardnumber", "sensitive", "personal"), ("salary", "sensitive", "personal"), ("birth", "sensitive", "personal"),
        ("address", "sensitive", "personal"), ("street", "sensitive", "personal"), ("postal", "sensitive", "personal"),
        ("zip", "sensitive", "personal"), ("postcode", "sensitive", "personal"),
        ("firstname", "sensitive", "personal"), ("lastname", "sensitive", "personal"), ("fullname", "sensitive", "personal"),
        ("createdat", "readOnly", "set by the app"), ("createdby", "readOnly", "set by the app"), ("updatedat", "readOnly", "set by the app"),
        ("modifiedat", "readOnly", "set by the app"), ("rowversion", "readOnly", "set by the database"),
    ];

    /// <summary>
    /// Where init writes: always vetoable.suggested.json, next to vetoable.json. The app reads only vetoable.json, so nothing init
    /// suggests is in force until a person keeps it there (ADR 0011 §5), and a person's own file - its comments included - is
    /// never rewritten (sprint 4 retro S4-13).
    /// </summary>
    public static string TargetFor(string path) => Path.ChangeExtension(path, ".suggested.json");

    /// <summary>What the app started by init prints when the model gave nothing that is not in vetoable.json already; the CLI reads it.</summary>
    public const string NothingNew = "vetoable: nothing new to suggest";

    private static readonly HashSet<string> StampedTimes = new(StringComparer.Ordinal)
    {
        "created", "createdat", "createdon", "creationtime", "lastmodified", "lastmodifiedat", "lastmodifiedon", "lastmodificationtime",
        "modified", "modifiedat", "modifiedon", "updated", "updatedat", "updatedon", "deletiontime", "deletedat", "deletedon",
    };

    private static readonly HashSet<string> StampedUsers = new(StringComparer.Ordinal)
    {
        "createdby", "creatorid", "lastmodifiedby", "lastmodifierid", "modifiedby", "updatedby", "deletedby", "deleterid",
    };

    private static readonly HashSet<string> DeletionColumns = new(StringComparer.Ordinal)
        { "deletedat", "deletedon", "deletiontime", "deletedby", "deleterid", "deleteddate", "deletedutc" };

    /// <summary>A boolean property that says "deleted" (IsDeleted, Deleted, IsSoftDeleted) on the type the column belongs to.</summary>
    private static bool HasDeletedFlag(ITypeBase type) =>
        type.GetProperties().Any(x => (Nullable.GetUnderlyingType(x.ClrType) ?? x.ClrType) == typeof(bool) && x.Name.Contains("deleted", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The conventional names of fields an app stamps on every save (audit columns, ABP's included), and a concurrency token the app
    /// sets (ConcurrencyStamp; a rowversion the database makes is already left out). A suggestion only: the person decides (ADR 0028 §4).
    /// </summary>
    internal static StampKind? StampOf(IProperty p)
    {
        if (p.IsKey() || p.IsForeignKey() || DiffCapture.IsOpaque(p)) return null;
        // Without a separate deleted flag the deletion column IS the deletion: an ordinary, visible, approved field (ADR 0028 §9).
        if (DeletionColumns.Contains(p.Name.ToLowerInvariant()) && !HasDeletedFlag(p.DeclaringType)) return null;
        var t = Nullable.GetUnderlyingType(DiffCapture.ProviderType(p)) ?? DiffCapture.ProviderType(p);
        var name = p.Name.ToLowerInvariant();
        if (p.IsConcurrencyToken && p.ValueGenerated == ValueGenerated.Never && (t == typeof(string) || t == typeof(Guid) || t == typeof(long) || t == typeof(int) || t == typeof(byte[])))
            return StampKind.Token;
        if (StampedTimes.Contains(name) && (t == typeof(DateTime) || t == typeof(DateTimeOffset))) return StampKind.Time;
        if (StampedUsers.Contains(name) && (t == typeof(string) || t == typeof(Guid) || t == typeof(int) || t == typeof(long))) return StampKind.Person;
        return null;
    }

    /// <summary>Suggestions added to <paramref name="existing"/>: only fields and entities nobody has written about yet.</summary>
    public static VetoableJson Suggest(IModel model, VetoableJson? existing)
    {
        var json = existing ?? new VetoableJson();
        foreach (var type in model.GetEntityTypes().Where(t => !t.IsOwned() && !t.HasSharedClrType && !VetoableModelBuilderExtensions.IsVetoableEntity(t)))
        {
            var name = type.ClrType.Name;
            // Fields of owned and complex types too, by path ("ShipToAddress.Street"); the name rules read the property's own name (ADR 0027 §3).
            foreach (var (path, p, _) in NestedFields.Of(type).Where(f => !f.Property.IsShadowProperty() && !(f.Property.IsKey() && !NestedFields.IsNestedPath(f.Path))))
            {
                var lower = p.Name.ToLowerInvariant();
                var rule = Rules.FirstOrDefault(r => lower.Contains(r.Part)); // not a pattern variable: Stryker's mutants of it do not compile (CS0170)
                var stamp = rule.Kind is "hidden" or "sensitive" ? null : StampOf(p); // personal data outranks "stamped" (CreatedByEmail)
                if (rule.Part is null && stamp is null) continue;
                if (!json.Entities.TryGetValue(name, out var entity)) json.Entities[name] = entity = new VetoableJson.JsonEntity { Source = "vetoable init" };
                if (entity.Fields.TryGetValue(path, out var written))
                {
                    // A person's word wins. An entry an earlier init wrote (before it knew "stamped") gets the new suggestion added, nothing else changes.
                    if (stamp is { } late && written.Stamped is null && written.Source?.StartsWith("suggested by init", StringComparison.Ordinal) == true)
                        entity.Fields[path] = new VetoableJson.JsonField
                        {
                            Description = written.Description, Hidden = written.Hidden, Sensitive = written.Sensitive, ReadOnly = written.ReadOnly,
                            Type = written.Type, Currency = written.Currency, DirectEdit = written.DirectEdit, Volatile = written.Volatile,
                            VolatileJson = written.VolatileJson, Stamped = late.ToString().ToLowerInvariant(), Source = written.Source,
                        };
                    continue;
                }
                var source = rule.Part is not null
                    ? $"suggested by init: the name '{path}' looks {rule.Why}; check it"
                    : $"suggested by init: '{path}' is written by the app on every save ({(p.IsConcurrencyToken ? "a concurrency token" : "its name")}); check it";
                var stamped = stamp?.ToString().ToLowerInvariant();
                entity.Fields[path] = rule.Kind switch
                {
                    "hidden" => new VetoableJson.JsonField { Hidden = true, Source = source },
                    "sensitive" => new VetoableJson.JsonField { Sensitive = true, Source = source },
                    "readOnly" => new VetoableJson.JsonField { ReadOnly = true, Stamped = stamped, Source = source },
                    _ => new VetoableJson.JsonField { Stamped = stamped, Source = source },
                };
            }
        }
        return json;
    }
}

/// <summary>Runs when VETOABLE_INIT names the app's vetoable.json: writes the suggestions next to it and stops the app (the CLI starts it for this only).</summary>
internal sealed class VetoableInitService<TContext>(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, IHostEnvironment environment) : IHostedService
    where TContext : DbContext
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (VetoableDesignTime.IsActive) return; // ADR 0019 §2
        var path = Environment.GetEnvironmentVariable(VetoableInit.Variable)!;
        if (!environment.IsDevelopment()) // a variable left in another environment must not stop the app (sprint 4 retro)
        {
            Console.Error.WriteLine($"vetoable: {VetoableInit.Variable} is set in {environment.EnvironmentName}; ignored (init runs in Development only).");
            return;
        }
        await using var scope = scopes.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<TContext>().Model;
        var existing = VetoableJson.Load(path);
        var before = VetoableJson.WriteForReading(existing ?? new VetoableJson());
        var after = VetoableJson.WriteForReading(VetoableInit.Suggest(model, existing));
        var target = VetoableInit.TargetFor(path);
        // The whole file as it would be with the suggestions kept: what is in vetoable.json already, plus the new entries.
        if (after == before) Console.WriteLine(VetoableInit.NothingNew);
        else
        {
            await File.WriteAllTextAsync(target, after, ct);
            Console.WriteLine($"vetoable: suggestions written to {target}; nothing in it is in force - the app reads only {path}. Copy what you keep.");
        }
        lifetime.ApplicationStarted.Register(lifetime.StopApplication); // stopping while the server still starts would fail the run
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
