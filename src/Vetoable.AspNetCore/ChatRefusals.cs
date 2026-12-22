using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.AspNetCore;

/// <summary>
/// A refused tool call's words come from the host (a business rule's message) and may quote a record's sensitive value: the
/// chat shows them through the value safety net (ADR 0016 §14), with the sensitive values of the records the conversation's
/// calls named - an <c>entity</c>/<c>key</c> pair, or an argument named after an entity (<c>orderId</c> → Order).
/// </summary>
internal static class ChatRefusals
{
    public const int MaxRecords = 20;

    public static async Task<IReadOnlyList<ChatMessageView>> MaskAsync(IServiceProvider sp, AgentConversation c, IReadOnlyList<ChatMessageView> views, CancellationToken ct)
    {
        if (!views.Any(v => v.Parts.Any(p => p.Kind == ChatPart.Refused && p.Text is { Length: > 0 }))) return views;
        if (sp.GetService<ISensitiveValues>() is not { } sensitive || sp.GetService<SemanticModel>() is not { } model) return views;
        var rows = Records(c, model);
        if (rows.Count == 0) return views;
        var at = DateTimeOffset.UnixEpoch;
        var probe = new ChangeSet
        {
            Id = Guid.Empty, Version = 0, Status = ChangeSetStatus.Pending, Author = c.Principal, Initiator = InitiatorKind.Agent,
            Action = new ActionCall("chat", "", "{}"), Diff = new Diff(rows, []), Fingerprint = "", RequiredApprovals = 1, CreatedAtUtc = at, ExpiresAtUtc = at,
        };
        var secret = await sensitive.OfAsync(probe, ct);
        if (secret.Count == 0) return views;
        return views.Select(v => v with
        {
            Parts = v.Parts.Select(p => p.Kind == ChatPart.Refused && p.Text is { } t ? p with { Text = PersonCard.Mask(t, secret) } : p).ToList(),
        }).ToList();
    }

    private static List<EntityChange> Records(AgentConversation c, SemanticModel model)
    {
        var found = new List<EntityChange>();
        void Add(string? entity, string? key)
        {
            if (entity is null || key is not { Length: > 0 } || found.Count >= MaxRecords || model.Entity(entity) is null) return;
            if (!found.Any(f => f.Entity == entity && f.Key == key)) found.Add(new EntityChange(entity, key, ChangeKind.Modified, []));
        }
        foreach (var call in c.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
        {
            if (call.Arguments is not { } args) continue;
            Add(Text(args.TryGetValue("entity", out var e) ? e : null), Text(args.TryGetValue("key", out var k) ? k : null));
            foreach (var (name, value) in args)
                if (name.Length > 2 && name.EndsWith("Id", StringComparison.OrdinalIgnoreCase)
                    && model.Entities.FirstOrDefault(e => string.Equals(e.Name, name[..^2], StringComparison.OrdinalIgnoreCase)) is { } entity)
                    Add(entity.Name, Text(value));
        }
        return found;
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } j => j.GetString(),
        JsonElement { ValueKind: JsonValueKind.Number } j => j.GetRawText(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };
}
