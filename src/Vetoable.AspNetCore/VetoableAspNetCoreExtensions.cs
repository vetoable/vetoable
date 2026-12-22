using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vetoable.Mcp;

namespace Vetoable.AspNetCore;

public static class VetoableAspNetCoreExtensions
{
    /// <summary>
    /// Rights from ASP.NET Core policies (<see cref="VetoablePolicies"/>). <typeparamref name="TDirectory"/> finds a user's claims
    /// by id (your user store or IdP): rights are re-checked at apply, usually in another person's request (R8), so a directory
    /// is required (B11). <see cref="CurrentRequestUserDirectory"/> exists for demos only: delegated applies then fail.
    /// </summary>
    public static IServiceCollection AddVetoableAuthorization<TDirectory>(this IServiceCollection services)
        where TDirectory : class, IVetoableUserDirectory
    {
        services.AddScoped<IVetoableUserDirectory, TDirectory>();
        return AddCore(services);
    }

    public static IServiceCollection AddVetoableAuthorization(this IServiceCollection services, Func<IServiceProvider, IVetoableUserDirectory> directory)
    {
        services.AddScoped(directory);
        return AddCore(services);
    }

    private static IServiceCollection AddCore(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.Replace(ServiceDescriptor.Singleton<IVetoableAuthorizer, AspNetCoreAuthorizer>());
        return services;
    }

    internal const string NoHttpContextAccessor =
        "UseTokenIdentity() reads the signed-in person from the HTTP request, and IHttpContextAccessor is not registered. " +
        "Add builder.Services.AddHttpContextAccessor(); (WithVetoableTools(o => o.UseTokenIdentity()) adds it for you).";

    /// <summary>The user the agent acts for comes from the request's access token (see <see cref="TokenIdentity"/>).</summary>
    /// <param name="isPerson">Replaces the default "signed-in user" rule (<see cref="TokenIdentity.HasUserSignIn"/>) for your IdP.</param>
    /// <remarks>
    /// It reads the request through <see cref="IHttpContextAccessor"/>, and <c>WithVetoableTools</c> registers that itself. Options
    /// used without <c>WithVetoableTools</c> need <c>builder.Services.AddHttpContextAccessor()</c>; the first call says so.
    /// </remarks>
    public static VetoableToolOptions UseTokenIdentity(this VetoableToolOptions options, Func<System.Security.Claims.ClaimsPrincipal, bool>? isPerson = null)
    {
        options.Needs += services => services.AddHttpContextAccessor(); // TryAdd: the app's own registration stays
        options.ResolveSubject = sp =>
        {
            var accessor = sp.GetService<IHttpContextAccessor>() ?? throw new InvalidOperationException(NoHttpContextAccessor);
            var http = accessor.HttpContext
                       ?? throw new VetoableForbiddenException("No HTTP request: token identity needs the HTTP transport.");
            var subject = TokenIdentity.ResolveSubject(http.User, options.AgentId, isPerson);
            // ADR 0016 §9: with the vetoable:staff policy, only staff tokens propose through MCP.
            if (subject is not null && !VetoableStaff.PassesAsync(http.RequestServices, http.User).GetAwaiter().GetResult())
                throw new VetoableForbiddenException("This is for the staff of this site (the vetoable:staff policy).");
            return subject;
        };
        return options;
    }
}
