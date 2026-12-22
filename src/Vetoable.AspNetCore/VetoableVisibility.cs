using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Vetoable.AspNetCore;

/// <summary>
/// May this person see this suggestion (ADR 0026 point 27)? The core's one rule, the same code its endpoints, lists, events and card use
/// (<see cref="PeopleView.MaySeeAsync"/>): the author, or someone who may approve it and sees every row it changes. It is about a person: for an assistant, also one acting for a person who sees the suggestion, the answer is false. A package asks here and never
/// builds a second rule. An unknown id answers false, the same as a hidden one.
/// </summary>
public interface IVetoableVisibility
{
    Task<bool> MaySeeAsync(Principal person, Guid changeSetId, CancellationToken ct = default);

    /// <summary>The ids among <paramref name="changeSetIds"/> that this person may see (unknown ids are left out).</summary>
    Task<IReadOnlySet<Guid>> VisibleAsync(Principal person, IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct = default);
}

public static class VetoableVisibilityExtensions
{
    /// <summary>Registers <see cref="IVetoableVisibility"/>. <c>AddVetoableEndpoints</c> and <c>AddVetoableConsoleExtension</c> do it too.</summary>
    public static IServiceCollection AddVetoableVisibility(this IServiceCollection services)
    {
        CoreVisibility.Register(services);
        return services;
    }
}

internal sealed class CoreVisibility(IChangeSetStore store, IVetoableAuthorizer authorizer, ChangeSetService service) : IVetoableVisibility
{
    public async Task<bool> MaySeeAsync(Principal person, Guid changeSetId, CancellationToken ct = default) =>
        await store.GetAsync(changeSetId, ct) is { } cs && await PeopleView.MaySeeAsync(authorizer, person, cs, ct, service);

    public async Task<IReadOnlySet<Guid>> VisibleAsync(Principal person, IReadOnlyCollection<Guid> changeSetIds, CancellationToken ct = default)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in changeSetIds.Distinct()) if (await MaySeeAsync(person, id, ct)) seen.Add(id);
        return seen;
    }

    internal static void Register(IServiceCollection services) => services.TryAddScoped<IVetoableVisibility, CoreVisibility>();
}
