using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore;

/// <summary>Policy names the host defines with the usual <c>AddAuthorization(o =&gt; o.AddPolicy(...))</c>.</summary>
public static class VetoablePolicies
{
    public const string Propose = "vetoable:propose";
    public const string Read = "vetoable:read";
    public const string Approve = "vetoable:approve";

    /// <summary>Who reads the whole audit log (ADR 0016 §3). Without this policy: the ids in <c>Vetoable:Auditors</c>.</summary>
    public const string Audit = "vetoable:audit";

    /// <summary>Who sees every run of the built-in agent (ADR 0016 §6). Without this policy: the ids in <c>Vetoable:AgentOperators</c>.</summary>
    public const string AgentRuns = "vetoable:agent-runs";

    /// <summary>Who sees how the assistant is doing, the review record (ADR 0024 §1). Without this policy: the ids in <c>Vetoable:ReviewRecordViewers</c>.</summary>
    public const string ReviewRecord = "vetoable:review-record";

    /// <summary>Who administers Vetoable (ADR 0016 §7). Without this policy: the ids in <c>Vetoable:Admins</c>.</summary>
    public const string Admin = "vetoable:admin";

    /// <summary>Who sees every setting in force (ADR 0030). Without this policy: the ids in <c>Vetoable:SettingsViewers</c>; an admin sees them either way.</summary>
    public const string Settings = "vetoable:settings";

    /// <summary>Who reads a sensitive field an effect names (ADR 0016 §12); resource "Entity.Field". Without it: <c>Vetoable:SensitiveReaders</c>.</summary>
    public const string Sensitive = "vetoable:sensitive";

    /// <summary>Who is staff (ADR 0016 §9): optional; when defined, every Vetoable endpoint, MCP and every right require it.</summary>
    public const string Staff = "vetoable:staff";

    /// <summary>The policy of a package's named right (ADR 0026 §5.9): <c>vetoable:lessons.manage</c>.</summary>
    public static string Right(string name) => $"vetoable:{name}";

    public static string ProposeAction(string actionName) => $"{Propose}:{actionName}";
    public static string ReadEntity(string entity) => $"{Read}:{entity}";
    public static string ApproveAction(string actionName) => $"{Approve}:{actionName}";
}

/// <summary>
/// The user's claims by id. Needed because rights are re-checked at apply (R8), often in another person's request
/// (the last approver), when the author's token is long gone. Implement it over the app's user store or IdP.
/// </summary>
public interface IVetoableUserDirectory
{
    Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct);
}

/// <summary>Default: only the user of the current request is known. Anyone else is unknown, so their rights are denied (fail closed).</summary>
public sealed class CurrentRequestUserDirectory(IHttpContextAccessor http) : IVetoableUserDirectory
{
    public Task<ClaimsPrincipal?> FindAsync(Principal subject, CancellationToken ct)
    {
        var user = http.HttpContext?.User;
        var id = VetoableClaims.UserId(user);
        return Task.FromResult(id == subject.Id ? user : null);
    }
}

/// <summary>
/// Vetoable's rights over ASP.NET Core policies. For each check: the specific policy (e.g. <c>vetoable:propose:refunds.issue</c>)
/// if defined, else the general one (<c>vetoable:propose</c>), else deny. The ActionCall / ChangeSet / entity name is passed as
/// the resource, so a requirement handler can look at arguments (e.g. "support may refund up to 100").
/// </summary>
public sealed class AspNetCoreAuthorizer(IServiceScopeFactory scopes) : IVetoableAuthorizer
{
    public Task<bool> CanProposeAsync(Principal p, ActionCall action, CancellationToken ct) =>
        Check(p, VetoablePolicies.ProposeAction(action.ActionName), VetoablePolicies.Propose, action, ct);

    public Task<bool> CanUseActionAsync(Principal p, string actionName, CancellationToken ct) =>
        Check(p, VetoablePolicies.ProposeAction(actionName), VetoablePolicies.Propose, actionName, ct);

    public Task<bool> CanReadAsync(Principal p, string entity, CancellationToken ct) =>
        Check(p, VetoablePolicies.ReadEntity(entity), VetoablePolicies.Read, entity, ct);

    public Task<bool> CanApproveAsync(Principal p, ChangeSet cs, CancellationToken ct) =>
        Check(p, VetoablePolicies.ApproveAction(cs.Action.ActionName), VetoablePolicies.Approve, cs, ct);

    public Task<bool> CanReadAuditAsync(Principal p, CancellationToken ct) => Closed(p, VetoablePolicies.Audit, l => l.IsAuditor(p), ct);
    public Task<bool> CanViewAgentRunsAsync(Principal p, CancellationToken ct) => Closed(p, VetoablePolicies.AgentRuns, l => l.IsAgentOperator(p), ct);
    public Task<bool> CanViewReviewRecordAsync(Principal p, CancellationToken ct) => Closed(p, VetoablePolicies.ReviewRecord, l => l.IsReviewRecordViewer(p), ct);
    public Task<bool> CanAdministerAsync(Principal p, CancellationToken ct) => Closed(p, VetoablePolicies.Admin, l => l.IsAdmin(p), ct);

    /// <summary>The policy <c>vetoable:settings</c> or the list <c>Vetoable:SettingsViewers</c>; a person who may administer sees the settings too (ADR 0030 §2).</summary>
    public async Task<bool> CanViewSettingsAsync(Principal p, CancellationToken ct) =>
        await Closed(p, VetoablePolicies.Settings, l => l.IsSettingsViewer(p), ct) || await CanAdministerAsync(p, ct);
    public Task<bool> CanReadSensitiveAsync(Principal p, string entity, string field, CancellationToken ct) =>
        Closed(p, VetoablePolicies.Sensitive, l => l.IsSensitiveReader(p), ct, $"{entity}.{field}");

    /// <summary>A named right a package declared (ADR 0026 §5.9): the host's policy <c>vetoable:&lt;name&gt;</c> (the resource passed) when it defines one, else the configured list.</summary>
    public Task<bool> CanAsync(Principal p, string right, string? resource, CancellationToken ct) =>
        !VetoablePackageRules.IsValidRight(right) ? Task.FromResult(false)
            : Closed(p, VetoablePolicies.Right(right), l => l.HasRight(p, right), ct, resource);

    /// <summary>
    /// A right that is closed by default (ADR 0016 §3): the host's policy when it defines one, else the configured list; only a
    /// person acting alone.
    /// </summary>
    private async Task<bool> Closed(Principal p, string policyName, Func<Vetoable.VetoableAccessLists, bool> list, CancellationToken ct, string? resource = null)
    {
        if (!Vetoable.VetoableAccessLists.IsPersonAlone(p)) return false;
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (await sp.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(policyName) is null)
            return list(new Vetoable.VetoableAccessLists(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()));
        return await Check(p, policyName, policyName, resource ?? policyName, ct);
    }

    /// <summary>A scope per check: handlers and the user directory are usually scoped (DbContext), Vetoable is a singleton (B10).</summary>
    private async Task<bool> Check(Principal p, string specific, string general, object resource, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var policies = sp.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policies.GetPolicyAsync(specific) ?? await policies.GetPolicyAsync(general);
        if (policy is null) return false; // nothing defined = nobody may
        var user = await sp.GetRequiredService<IVetoableUserDirectory>().FindAsync(p.Subject, ct);
        if (user is null) return false;
        if (!await VetoableStaff.PassesAsync(sp, user)) return false; // not staff: no right at all, an agent acting for them neither
        return (await sp.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, resource, policy)).Succeeded;
    }
}
