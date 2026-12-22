using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore;

/// <summary>
/// Who may still approve a waiting change, by name (ADR 0022): only when the approvers are the <c>Vetoable:Approvers</c> list
/// (the default authorizer). A custom <see cref="IVetoableAuthorizer"/> answers for one person at a time and cannot list a
/// group, so then it is null and the window says "1 more approval needed".
/// </summary>
internal static class ApproverNames
{
    public static async Task<IReadOnlyList<string>?> OfAsync(IServiceProvider sp, ChangeSet cs, PeopleNames names, CancellationToken ct)
    {
        if (cs.Status != ChangeSetStatus.Pending || sp.GetService(typeof(IVetoableAuthorizer)) is not DefaultVetoableAuthorizer list) return null;
        var service = (ChangeSetService)sp.GetService(typeof(ChangeSetService))!;
        var selfApproval = service.Options.AllowSelfApprovalInDevelopment;
        var shown = new List<string>();
        foreach (var id in list.Approvers.Order(StringComparer.Ordinal))
        {
            var person = Principal.Human(id);
            if (cs.Approvals.Any(a => a.ApproverId == id)) continue; // decided already
            if (!selfApproval && cs.Author.Subject.Kind == PrincipalKind.Human && cs.Author.Subject.Id == id) continue; // not on their own
            if (!await service.MayDecideAsync(person, cs, ct)) continue; // the one rule: the right and every row (ADR 0006) - nobody is named who would be refused
            shown.Add(await names.OfAsync(person, ct));
        }
        return shown;
    }

}
