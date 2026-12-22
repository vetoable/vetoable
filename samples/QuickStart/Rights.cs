using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Vetoable;
using Vetoable.AspNetCore;

namespace QuickStart;

// The examples of docs/who-can-do-what.md. They compile here; the quick start does not register them.

public static class RightsFromRoles
{
    public static void Register(IServiceCollection services)
    {
        // snippet: roles
        services.AddVetoableAuthorization<StaffDirectory>();
        services.AddSingleton<IAuthorizationHandler, RefundsOverHandler>();
        services.AddAuthorization(o =>
        {
            o.AddPolicy("vetoable:staff", p => p.RequireRole("Staff"));
            o.AddPolicy("vetoable:read", p => p.RequireRole("Staff"));
            o.AddPolicy("vetoable:propose", p => p.RequireRole("Staff"));
            o.AddPolicy("vetoable:approve", p => p.RequireRole("Approvers"));
            o.AddPolicy("vetoable:approve:catalog.price", p => p.RequireRole("Pricing"));
            o.AddPolicy("vetoable:approve:refunds.issue", p => p.AddRequirements(new RefundsOver(500m)));
            o.AddPolicy("vetoable:audit", p => p.RequireRole("Auditors"));
            o.AddPolicy("vetoable:settings", p => p.RequireRole("Owners"));
            o.AddPolicy("vetoable:sensitive", p => p.RequireRole("Finance"));
        });
        // end snippet
    }
}

// snippet: refunds-over
/// <summary>Refunds up to the limit: any approver. Above it: only Finance.</summary>
public sealed record RefundsOver(decimal Limit) : IAuthorizationRequirement;

public sealed class RefundsOverHandler : AuthorizationHandler<RefundsOver, ChangeSet>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, RefundsOver requirement, ChangeSet change)
    {
        var amount = JsonDocument.Parse(change.Action.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal();
        if (context.User.IsInRole("Finance") || (amount <= requirement.Limit && context.User.IsInRole("Approvers")))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
// end snippet

// snippet: directory
/// <summary>A person's roles by id, read from the app's own table at every check.</summary>
public sealed class StaffDirectory(ShopContext db) : IVetoableUserDirectory
{
    public async Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct)
    {
        var groups = await db.StaffGroups.Where(g => g.UserId == subject.Id).Select(g => g.Group).ToListAsync(ct);
        if (groups.Count == 0) return null; // not staff, or removed: no rights at all
        var claims = groups.Select(g => new Claim(ClaimTypes.Role, g)).Append(new Claim("sub", subject.Id));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "shop"));
    }
}
// end snippet

// snippet: authorizer
/// <summary>Every right, asked of the app's own users table at the moment it is needed.</summary>
public sealed class ShopAuthorizer(IServiceScopeFactory scopes) : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal person, ActionCall action, CancellationToken ct) => InGroupAsync(person, "Staff", ct);
    public Task<bool> CanReadAsync(Principal person, string entity, CancellationToken ct) => InGroupAsync(person, "Staff", ct);

    // "May this person approve this change?"
    public async Task<bool> CanApproveAsync(Principal person, ChangeSet change, CancellationToken ct) => change.Action.ActionName switch
    {
        "catalog.price" => await InGroupAsync(person, "Pricing", ct),
        "refunds.issue" when Amount(change) > 500m => await InGroupAsync(person, "Finance", ct),
        _ => await InGroupAsync(person, "Approvers", ct),
    };

    // Closed by default; here by group, and only for a person acting alone (never an assistant for them).
    public Task<bool> CanReadAuditAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Auditors", ct);
    public Task<bool> CanViewAgentRunsAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanViewReviewRecordAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanAdministerAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanViewSettingsAsync(Principal person, CancellationToken ct) => AloneInGroupAsync(person, "Admins", ct);
    public Task<bool> CanReadSensitiveAsync(Principal person, string entity, string field, CancellationToken ct) =>
        AloneInGroupAsync(person, "Finance", ct);

    private static decimal Amount(ChangeSet change) =>
        JsonDocument.Parse(change.Action.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal();

    private Task<bool> AloneInGroupAsync(Principal person, string group, CancellationToken ct) =>
        person.Kind == PrincipalKind.Human && person.Actor is null ? InGroupAsync(person, group, ct) : Task.FromResult(false);

    private async Task<bool> InGroupAsync(Principal person, string group, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
        return await db.StaffGroups.AnyAsync(g => g.UserId == person.Id && g.Group == group, ct);
    }
}
// end snippet

public static class RightsFromTable
{
    public static void Register(IServiceCollection services)
    {
        // snippet: authorizer-register
        services.AddSingleton<IVetoableAuthorizer, ShopAuthorizer>();
        // end snippet
    }
}
