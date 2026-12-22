using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Agent;

/// <summary>
/// The bridge to Microsoft Agent Framework and any Microsoft.Extensions.AI host that uses FunctionInvokingChatClient
/// (ADR 0013). Vetoable's action tools become approval-required functions: the host's own approval UI asks the person in the
/// chat "submit this for approval?" and can show a preview of the change; only a "yes" makes the ChangeSet, which is then
/// approved by checkers in Vetoable as always. Read tools are never wrapped.
/// </summary>
public static class ApprovalBridge
{
    /// <summary>The toolset's tools, with every proposing tool wrapped in <see cref="ApprovalRequiredAIFunction"/>.</summary>
    public static IList<AITool> WithUserConfirmation(IEnumerable<AIFunction> tools) =>
        tools.Select(t => VetoableToolset.ReservedTools.Contains(t.Name) ? (AITool)t : new ApprovalRequiredAIFunction(t)).ToList();

    /// <summary>
    /// What the call in an approval request would change, for the person deciding (a dry run; nothing is stored). Only the
    /// entities the person may read are shown; the rest are counted.
    /// </summary>
    public static async Task<ProposalPreview> PreviewAsync(IServiceProvider services, ToolApprovalRequestContent request, Principal person, CancellationToken ct = default)
    {
        var call = request.ToolCall as FunctionCallContent ?? throw new VetoableException("Only function calls can be previewed.");
        var registry = services.GetRequiredService<ActionRegistry>();
        var action = registry.Actions.FirstOrDefault(a => VetoableToolset.ToolName(a.Name) == call.Name)
                     ?? throw new VetoableException($"'{call.Name}' is not a Vetoable action.");
        var args = JsonSerializer.Serialize(call.Arguments ?? new Dictionary<string, object?>());
        var diff = await services.GetRequiredService<ChangeSetService>().PreviewAsync(registry.CallJson(action.Name, args), person, ct);
        var auth = PackageAwareAuthorizer.Wrap(services.GetRequiredService<IVetoableAuthorizer>(), services.GetService<IPackageEntityMap>());
        var shown = new List<EntityChange>();
        var hidden = false;
        foreach (var change in diff.Changes)
            if (await auth.CanReadAsync(person.Subject, change.Entity, ct)) shown.Add(change); else hidden = true;
        return new ProposalPreview(action.Name, action.Attribute.Description, shown, hidden,
            hidden ? diff.Effects.Select(e => e.Kind).ToList() : diff.Effects.Select(e => $"{e.Kind}: {EffectText.ForPeople(e.Description, diff)}").ToList()); // no raw {{ref}} (review A-2)
    }
}

/// <summary>A proposal as the person in the chat sees it before saying "submit".</summary>
public sealed record ProposalPreview(string Action, string? Description, IReadOnlyList<EntityChange> Changes, bool HasChangesYouCannotSee, IReadOnlyList<string> Effects)
{
    /// <summary>A few lines for a chat bubble.</summary>
    public override string ToString() =>
        $"{Description ?? Action}\n" + string.Join("\n", Changes.SelectMany(c => c.Fields.Select(f => $"- {c.Entity} {c.Key}: {f.Field} {f.Before ?? "—"} → {f.After ?? "—"}")))
        + (HasChangesYouCannotSee ? "\n- (and changes to records you may not see)" : "")
        + (Effects.Count > 0 ? "\nThen: " + string.Join("; ", Effects) : "");
}
