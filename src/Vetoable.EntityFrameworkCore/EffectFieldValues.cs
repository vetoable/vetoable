using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// At delivery, after apply (ADR 0016 §12): every field reference of an effect ("{{field Customer 2 Email}}") becomes the
/// field's value as it is now, read the way diffs format values. Only the handler gets it; the stored effect keeps the
/// reference. A row that no longer exists fails the delivery: retried, then poison, like any handler error.
/// </summary>
internal static class EffectFieldValues
{
    public static async Task<OutboxMessage> FillAsync(IServiceProvider sp, OutboxMessage message, CancellationToken ct)
    {
        var fields = EffectText.Fields(message.Description).Concat(EffectText.Fields(message.PayloadJson)).Distinct().ToList();
        if (fields.Count == 0) return message;
        var current = sp.GetRequiredService<ICurrentValues>();
        var values = new Dictionary<EffectField, string>();
        foreach (var row in fields.GroupBy(f => (f.Entity, f.Key)))
        {
            var now = await current.ReadAsync(new RecordRef(row.Key.Entity, row.Key.Key), ct)
                      ?? throw new InvalidOperationException($"The effect names {row.Key.Entity} {row.Key.Key}, which no longer exists.");
            foreach (var f in row)
                values[f] = now.TryGetValue(f.Field, out var v) ? v ?? "" : throw new InvalidOperationException($"{f.Entity} has no field {f.Field}.");
        }
        return message with
        {
            Description = EffectText.ReplaceFields(message.Description, f => values[f]),
            PayloadJson = EffectText.ReplaceFields(message.PayloadJson,
                f => JsonEncodedText.Encode(values[f], System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString()),
        };
    }
}
