using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>
/// The optional positive staff gate (ADR 0016 §9): when the host defines the policy <see cref="VetoablePolicies.Staff"/>, only
/// users who meet it use Vetoable's staff endpoints, MCP, and the rights the ASP.NET Core authorizer gives. Without it any
/// signed-in user who is not a marked customer counts as staff - said once at startup.
/// </summary>
internal static class VetoableStaff
{
    public const string Warning = "Staff endpoints accept any signed-in user. If your site has customer accounts, define the `vetoable:staff` policy " +
                                  "or mark customers with `vetoable_kind=customer`.";

    public static async Task<AuthorizationPolicy?> PolicyAsync(IServiceProvider sp) =>
        sp.GetService<IAuthorizationPolicyProvider>() is { } provider ? await provider.GetPolicyAsync(VetoablePolicies.Staff) : null;

    /// <summary>The user meets the staff policy, or there is none.</summary>
    public static async Task<bool> PassesAsync(IServiceProvider sp, ClaimsPrincipal user) =>
        await PolicyAsync(sp) is not { } policy || (await sp.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, null, policy)).Succeeded;

    /// <summary>At mapping: without the policy, the warning once (VetoableHealth, logged at startup).</summary>
    internal static void WarnIfOpen(IEndpointRouteBuilder app)
    {
        if (PolicyAsync(app.ServiceProvider).GetAwaiter().GetResult() is null)
            app.ServiceProvider.GetService<VetoableHealth>()?.WarnOnce("vetoable:staff", Warning);
    }
}
