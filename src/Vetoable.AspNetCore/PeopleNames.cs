using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.AspNetCore;

/// <summary>
/// A person's name for people's eyes (ADR 0016 §11): the host's <see cref="IVetoablePeople"/>, else the user directory's
/// <c>name</c> claim, else the signed-in user's own <c>name</c> claim when it is them, else the id. Remembered per request.
/// When the host's <see cref="IVetoablePeople"/> throws, the person is shown by the id alone: a name is never worth a failed page.
/// </summary>
internal sealed class PeopleNames(IServiceProvider sp)
{
    private readonly Dictionary<string, string> _known = new(StringComparer.Ordinal);
    private bool _hostFailed;

    public async Task<string> OfAsync(Principal person, CancellationToken ct)
    {
        if (_known.TryGetValue(person.Id, out var known)) return known;
        var (fromHost, failed) = _hostFailed ? (null, true) : await HostPeople.NameAsync(sp, person.Subject, ct);
        _hostFailed = failed; // not asked again in this request: every row would wait for the same failure
        var name = failed ? person.Id : fromHost is { Length: > 0 } ? fromHost : await FindAsync(person.Subject, ct) ?? person.Id;
        return _known[person.Id] = name;
    }

    private async Task<string?> FindAsync(Principal person, CancellationToken ct)
    {
        await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IVetoableUserDirectory>() is { } directory
            && (await directory.FindAsync(person, ct))?.FindFirstValue("name") is { Length: > 0 } fromDirectory) return fromDirectory;
        var user = sp.GetService<IHttpContextAccessor>()?.HttpContext?.User;
        return VetoableClaims.UserId(user) == person.Id && user?.FindFirstValue("name") is { Length: > 0 } own ? own : null;
    }
}

/// <summary>
/// The one place that asks the host's <see cref="IVetoablePeople"/>. It is the host's code and may throw (its user service is
/// down): then the name is not known, the caller shows the id, and the host's log says so once, at warning, not on every row.
/// A request that was cancelled is not a failure of the host and is not caught.
/// </summary>
internal static class HostPeople
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ILoggerFactory, object> Warned = new();

    public static async Task<(string? Name, bool Failed)> NameAsync(IServiceProvider sp, Principal person, CancellationToken ct)
    {
        if (sp.GetService<IVetoablePeople>() is not { } people) return (null, false);
        try { return (await people.NameAsync(person, ct), false); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (sp.GetService<ILoggerFactory>() is { } loggers && Warned.TryAdd(loggers, loggers))
                loggers.CreateLogger("Vetoable").LogWarning(e, "IVetoablePeople.NameAsync threw ({Error}): people are shown by their ids until it answers again. " +
                    "This is logged once.", e.GetType().Name);
            return (null, true);
        }
    }
}
