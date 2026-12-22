using System.Text.Json;
using Vetoable.AspNetCore;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>
/// The planned email as the change's approvers read it (ADR 0016 §12): the customer's fields the shop names with
/// outbox.Field are filled in only if an approver may read them (PersonFieldPolicy; in the sandbox Nora and Marcus are on
/// Vetoable:SensitiveReaders), else ***. The library's own answer reads them per person: Priya, the author, gets ***.
/// </summary>
internal static class PlannedEmails
{
    public static async Task<IReadOnlyList<PlannedEmail>> ForApproversAsync(IServiceProvider services, ChangeSet cs, Diff diff, CancellationToken ct)
    {
        var emails = diff.Effects.Where(e => e.Kind == "email").ToList();
        if (emails.Count == 0) return [];
        var vetoable = services.GetRequiredService<ChangeSetService>();
        Principal? approver = null;
        foreach (var id in CellFactory.Approvers)
            if (await vetoable.MayApproveAsync(Principal.Human(id), cs, ct)) { approver = Principal.Human(id); break; }
        var fields = approver is null ? null
            : new PersonFieldPolicy(services.GetRequiredService<IVetoableAuthorizer>(), approver, services.GetService<SemanticModel>());
        var current = services.GetRequiredService<ICurrentValues>();
        var shown = new List<PlannedEmail>();
        foreach (var e in emails)
        {
            var values = new Dictionary<EffectField, string>();
            foreach (var f in EffectText.Fields(e.PayloadJson))
                values[f] = fields is not null && await fields.MayReadAsync(f.Entity, f.Field, ct) ? await ValueAsync(current, diff, f, ct) : EffectText.Masked;
            var payload = EffectText.ReplaceFields(e.PayloadJson,
                f => JsonEncodedText.Encode(values[f], System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString());
            if (ChangeCards.Email(payload) is { } email) shown.Add(email);
        }
        return shown;
    }

    /// <summary>The value the change writes to the field, else the value now; *** for a row that is gone.</summary>
    private static async Task<string> ValueAsync(ICurrentValues current, Diff diff, EffectField f, CancellationToken ct)
    {
        if (diff.Changes.FirstOrDefault(c => c.Entity == f.Entity && c.Key == f.Key)?.Fields.FirstOrDefault(x => x.Field == f.Field) is { } written)
            return written.After ?? "";
        return await current.ReadAsync(new RecordRef(f.Entity, f.Key), ct) is { } now ? now.GetValueOrDefault(f.Field) ?? "" : EffectText.Masked;
    }
}
