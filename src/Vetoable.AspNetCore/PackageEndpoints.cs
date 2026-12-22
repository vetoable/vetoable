using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>
/// Endpoints of a package (ADR 0026 point 10): <see cref="MapVetoable"/> maps them under <c>/vetoable/&lt;PackageId&gt;</c> inside a group the core
/// guards: a signed-in person is required (an agent's token is not one), a write needs the request header of the console (CSRF), the
/// staff policy applies, and an exception becomes a problem in Vetoable's words. A package maps its routes on the group and adds
/// its own named-right check where it needs one (<c>IVetoableAuthorizer.CanAsync</c>).
/// </summary>
public interface IVetoableEndpoints
{
    /// <summary>The id of a registered package.</summary>
    string PackageId { get; }

    void Map(RouteGroupBuilder group);
}

/// <summary>
/// A section a package adds to the console (ADR 0026 point 10): a same-origin module that defines a custom element. <c>/meta</c> lists it
/// for people who have <see cref="Right"/> (or when it has none); the console imports the module once and shows the element. No core window is patched.
/// </summary>
public interface IVetoableConsoleExtension
{
    /// <summary>Lower-case letters, digits and dashes; the route is <c>#/ext/&lt;Id&gt;</c>.</summary>
    string Id { get; }
    string Title { get; }

    /// <summary>"main" (beside the Inbox) or "admin" (under the line).</summary>
    string Group => "main";

    /// <summary>
    /// The module's address on this site ("/lessons/console.js"): a path, never another site. Leave it out when the script is an embedded resource
    /// (<see cref="ScriptResource"/>): the core then serves it and <c>/meta</c> gives its path.
    /// </summary>
    string Script => "";

    /// <summary>
    /// The assembly that holds the script as an embedded resource (ADR 0026 point 24); with <see cref="ScriptResource"/>. The core serves it next to its
    /// own console files, open to anyone like them (it is code, not data), so a host that signs in by bearer token can still <c>import()</c> it.
    /// </summary>
    System.Reflection.Assembly? ScriptAssembly => null;

    /// <summary>The manifest resource name of the script, a <c>.js</c> file of at most 1 MiB.</summary>
    string? ScriptResource => null;

    /// <summary>The custom element the module defines ("lessons-page").</summary>
    string Element { get; }

    /// <summary>The named right that decides who sees it; null: everyone who may use the console.</summary>
    string? Right => null;

    /// <summary>
    /// The source id of added instructions this section shows on a card (ADR 0026 point 6, the card slot), normally the package's id. With
    /// <see cref="CardElement"/>: a card whose instructions include that source shows the element.
    /// </summary>
    string? CardSource => null;

    /// <summary>A custom element the same module defines; the card gives it <c>change-id</c> and the property <c>refs</c> (source, id, version).</summary>
    string? CardElement => null;
}

internal sealed record MetaExtension(string Id, string Title, string Group, string Script, string Element, string? Right, string? CardSource = null, string? CardElement = null);

public static partial class VetoablePackageExtensions
{
    [GeneratedRegex("^[a-z][a-z0-9-]{1,31}$")] private static partial Regex IdPattern();
    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)+$")] private static partial Regex ElementPattern();

    public static IServiceCollection AddVetoableEndpoints(this IServiceCollection services, IVetoableEndpoints endpoints)
    {
        if (!VetoablePackageRules.IsValidId(endpoints.PackageId)) throw new InvalidOperationException($"Package id '{endpoints.PackageId}' is not valid.");
        CoreVisibility.Register(services); // the one visibility rule, for the package's endpoints (ADR 0026 point 27)
        return services.AddSingleton(endpoints);
    }

    public static IServiceCollection AddVetoableConsoleExtension(this IServiceCollection services, IVetoableConsoleExtension x)
    {
        if (!IdPattern().IsMatch(x.Id)) throw new InvalidOperationException($"Console section id '{x.Id}' must be lower-case letters, digits and dashes.");
        if (!ElementPattern().IsMatch(x.Element)) throw new InvalidOperationException($"'{x.Element}' is not a custom element name (lower case, with a dash).");
        if (x.ScriptResource is not null || x.ScriptAssembly is not null) ConsoleModules.Read(x); // missing, not .js or too big: stops here
        else if (!x.Script.StartsWith('/') || x.Script.StartsWith("//", StringComparison.Ordinal) || x.Script.Contains("://", StringComparison.Ordinal) || x.Script.Contains('\\'))
            throw new InvalidOperationException($"The module of console section '{x.Id}' must be a path on this site, not '{x.Script}'.");
        if ((x.CardSource is null) != (x.CardElement is null)) throw new InvalidOperationException($"Console section '{x.Id}': CardSource and CardElement go together.");
        if (x.CardSource is { } cs && !VetoablePackageRules.IsValidId(cs)) throw new InvalidOperationException($"CardSource '{cs}' is not a source id (a package id).");
        if (x.CardElement is { } ce && !ElementPattern().IsMatch(ce)) throw new InvalidOperationException($"'{ce}' is not a custom element name (lower case, with a dash).");
        if (x.Group is not ("main" or "admin")) throw new InvalidOperationException($"Console section group is main or admin, not '{x.Group}'.");
        if (x.Right is { } r && !VetoablePackageRules.IsValidRight(r)) throw new InvalidOperationException($"'{r}' is not a named right.");
        if (services.Any(d => d.ServiceType == typeof(IVetoableConsoleExtension) && d.ImplementationInstance is IVetoableConsoleExtension o && o.Id == x.Id))
            throw new InvalidOperationException($"Console section '{x.Id}' is registered twice.");
        CoreVisibility.Register(services);
        return services.AddSingleton(x);
    }

    /// <summary>The path the console imports: the section's own, or the core's route for an embedded script (by content hash).</summary>
    private static string ScriptOf(IVetoableConsoleExtension x, string pathBase) =>
        x.ScriptResource is null ? x.Script : ConsoleModules.PathOf(x.Id, ConsoleModules.Of(x).Hash, pathBase);

    /// <summary>Maps the endpoints of every registered package (<see cref="IVetoableEndpoints"/>); <c>MapVetoable()</c> does it.</summary>
    public static IEndpointRouteBuilder MapVetoablePackages(this IEndpointRouteBuilder app)
    {
        var registered = app.ServiceProvider.GetServices<IVetoablePackage>().Select(p => p.PackageId).ToHashSet(StringComparer.Ordinal);
        // The real route table too (not only the reserved list): a package may not take a first segment that something already maps under /vetoable.
        var taken = app.DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "")
            .Where(t => t.StartsWith("/vetoable/", StringComparison.Ordinal)).Select(t => t.Split('/')[2]).ToHashSet(StringComparer.Ordinal);
        foreach (var endpoints in app.ServiceProvider.GetServices<IVetoableEndpoints>())
        {
            if (taken.Contains(endpoints.PackageId)) throw new InvalidOperationException($"Endpoints of '{endpoints.PackageId}': /vetoable/{endpoints.PackageId} is already a route of this host.");
            if (!registered.Contains(endpoints.PackageId)) throw new InvalidOperationException($"Endpoints of '{endpoints.PackageId}': no package with that id is registered (AddVetoablePackage).");
            var group = app.MapGroup($"/vetoable/{endpoints.PackageId}");
            group.AddEndpointFilter(async (context, next) =>
            {
                var result = await VetoableEndpoint.Run(context.HttpContext, VetoablePackageHttp.Person,
                    async (_, _, _) => { var answer = await next(context); return answer as IResult ?? Results.Json(answer); });
                return result;
            });
            endpoints.Map(group);
        }
        ConsoleModules.Map(app, app.ServiceProvider.GetServices<IVetoableConsoleExtension>()); // scripts embedded in a package (ADR 0026 point 24)
        return app;
    }

    internal static async Task<IReadOnlyList<MetaExtension>> ForAsync(IServiceProvider sp, Principal me, bool person, CancellationToken ct, string pathBase = "")
    {
        var shown = new List<MetaExtension>();
        var auth = sp.GetRequiredService<IVetoableAuthorizer>();
        foreach (var x in sp.GetServices<IVetoableConsoleExtension>())
            if (person && (x.Right is null || await auth.CanAsync(me, x.Right, null, ct)))
                shown.Add(new MetaExtension(x.Id, x.Title, x.Group, ScriptOf(x, pathBase), x.Element, x.Right, x.CardSource, x.CardElement));
        return shown;
    }
}
