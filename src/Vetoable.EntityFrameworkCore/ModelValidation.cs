using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Vetoable.EntityFrameworkCore;

/// <summary>Startup check (ADR 0003): every mapped value must be one a change can show and fingerprint. Lists everything to fix at once.</summary>
internal static class ModelValidation
{
    public static void ThrowIfUnsupported(IModel model)
    {
        var problems = new List<string>();
        // A type whose shape cannot be shown (owned JSON, a collection of owned rows) does not stop the app: an action that writes
        // it is refused in the run (ADR 0027 §5), and Vetoable says so at startup (see Unshowable).
        foreach (var type in model.GetEntityTypes().Where(t => !VetoableModelBuilderExtensions.IsVetoableEntity(t.ClrType) && NestedFields.Unshowable(t) is null))
        foreach (var p in AllProperties(type))
        {
            var provider = DiffCapture.ProviderType(p);
            if (!DiffCapture.IsSupported(provider) && !DiffCapture.IsOpaque(p)) // a key or foreign key must be shown (ADR 0019 §1)
                problems.Add($"{type.DisplayName()}.{p.Name} ({provider.Name})");
        }
        problems.AddRange(UnsupportedShapes(model));
        if (problems.Count > 0)
            throw new InvalidOperationException(
                "Vetoable cannot show changes to these properties or shapes (map values to simple types with a ValueConverter; the shapes come in v0.2): "
                + string.Join(", ", problems));
    }

    /// <summary>Types whose shape a change cannot show (ADR 0027 §5): one line each, "IdentityUserPasskey.Data (owned JSON)".</summary>
    public static IReadOnlyList<string> Unshowable(IModel model) =>
        model.GetEntityTypes().Where(t => !VetoableModelBuilderExtensions.IsVetoableEntity(t.ClrType))
            .SelectMany(NestedFields.Problems).ToList();

    /// <summary>Fields Vetoable does not show (ADR 0019 §1): one startup line each, "CatalogItem.Embedding (Vector)".</summary>
    public static IReadOnlyList<string> NotShown(IModel model) =>
        model.GetEntityTypes().Where(t => !VetoableModelBuilderExtensions.IsVetoableEntity(t))
            .SelectMany(t => AllProperties(t).Where(DiffCapture.IsOpaque).Select(p => $"{t.DisplayName()}.{p.Name} ({DiffCapture.TypeName(p)})"))
            .ToList();

    /// <summary>Shapes refused at startup in v0.1 (matrix C5): a key with generated and non-generated parts.</summary>
    private static IEnumerable<string> UnsupportedShapes(IModel model)
    {
        foreach (var type in model.GetEntityTypes().Where(t => !VetoableModelBuilderExtensions.IsVetoableEntity(t.ClrType) && NestedFields.Unshowable(t) is null))
            if (type.FindPrimaryKey() is { Properties.Count: > 1 } pk
                && pk.Properties.Any(p => p.ValueGenerated != ValueGenerated.Never) && pk.Properties.Any(p => p.ValueGenerated == ValueGenerated.Never))
                yield return $"{type.DisplayName()} (key with generated and non-generated parts; v0.2)"; // C5
    }

    private static IEnumerable<IProperty> AllProperties(IEntityType t) =>
        t.GetDeclaredProperties().Concat(t.GetDeclaredComplexProperties().SelectMany(c => c.ComplexType.GetProperties()));
}
