using System.Text.Json;

namespace Vetoable;

/// <summary>
/// One transition of a ChangeSet as a CloudEvents 1.0 event (ADR 0005 §1). Id = "{changeSetId}:{version}", so a consumer can
/// deduplicate. Data has status, approvals and a reason written for people - never field values.
/// </summary>
public sealed record ChangeSetEvent(string Id, string Type, Guid Subject, DateTimeOffset Time, string DataJson)
{
    public const string Source = "urn:vetoable";

    public static ChangeSetEvent For(ChangeSet cs, AuditDraft audit) => new(
        $"{cs.Id}:{cs.Version}",
        TypeFor(audit.Event),
        cs.Id,
        audit.AtUtc,
        JsonSerializer.Serialize(new
        {
            status = cs.Status.ToString(),
            version = cs.Version,
            action = cs.Action.ActionName,
            author = cs.Author.AuditId,
            actor = audit.ActorId,
            requiredApprovals = cs.RequiredApprovals,
            approvals = cs.ApproveCount,
            reason = cs.StatusReason,
            changes = cs.Diff.Changes.Count,
        }));

    /// <summary>The CloudEvents JSON envelope written to the outbox.</summary>
    public string ToCloudEvent() => JsonSerializer.Serialize(new
    {
        specversion = "1.0",
        id = Id,
        source = Source,
        type = Type,
        subject = Subject.ToString(),
        time = Time,
        datacontenttype = "application/json",
        data = JsonDocument.Parse(DataJson).RootElement,
    });

    /// <summary>Back from the CloudEvents JSON of the outbox.</summary>
    public static ChangeSetEvent FromCloudEvent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return new ChangeSetEvent(r.GetProperty("id").GetString()!, r.GetProperty("type").GetString()!, Guid.Parse(r.GetProperty("subject").GetString()!),
            r.GetProperty("time").GetDateTimeOffset(), r.GetProperty("data").GetRawText());
    }

    /// <summary>The ChangeSet version this event announces (its id is "{changeSetId}:{version}").</summary>
    public long Version => long.Parse(Id[(Id.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The CloudEvents type of an audit event: "RevertProposed" → "vetoable.changeset.revert_proposed".</summary>
    public static string TypeFor(string auditEvent) => "vetoable.changeset." + Snake(auditEvent);

    private static string Snake(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
