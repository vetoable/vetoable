using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>
/// Who the signed-in person is, for every endpoint of people. (The per-change event stream that lived here was removed before
/// v0.1, ADR 0022: the shared stream /vetoable/events covers the list and the card.)
/// </summary>
public static class ChangeSetEventStream
{
    /// <summary>A person signed in (not a machine, not an agent acting for them).</summary>
    public static Principal? Person(HttpContext http) => Person(http.User);

    /// <summary>A person signed in (not a machine, not an agent acting for them), from any ClaimsPrincipal (Blazor's too).</summary>
    public static Principal? Person(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true || user.FindFirst("act") is not null || !TokenIdentity.HasUserSignIn(user)) return null;
        if (VetoableClaims.IsCustomer(user)) return null; // a customer is not staff: refused by kind (ADR 0016 §9)
        return VetoableClaims.UserId(user) is { } sub ? Principal.Human(sub) : null;
    }
}
