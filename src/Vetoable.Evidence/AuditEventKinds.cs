namespace Vetoable;

/// <summary>The audit event a question writes (ADR 0023): its payload is {"questionId": ...}, never the text.</summary>
public static class QuestionAudit
{
    public const string Asked = "Asked", Answered = "Answered";

    /// <summary>A question's entry: in the chain, but it moves no version of the change set.</summary>
    public static bool IsQuestion(string auditEvent) => auditEvent is Asked or Answered;

}

/// <summary>
/// An entry a package writes into the audit chain (ADR 0026 §5.8): its event starts with the package id and a dot ("pro.LessonSwitchedOff").
/// A core event never has a dot, so such an entry can never be taken for a decision, and it moves no version of a change set.
/// </summary>
public static class PackageAudit
{
    public const int MaxPayload = 4000;

    public static bool IsPackageEvent(string auditEvent) => auditEvent.Contains('.', StringComparison.Ordinal);

    /// <summary>The package id of an event ("pro" of "pro.LessonSwitchedOff"); null for a core event.</summary>
    public static string? PackageOf(string auditEvent) => auditEvent.IndexOf('.') is var at and > 0 ? auditEvent[..at] : null;
}

/// <summary>What the audit chain's version count rules out: an entry that moves no version of a change set.</summary>
public static class AuditEvents
{
    /// <summary>A question (ADR 0023) or an entry of a package (ADR 0026 point 8): in a change set's chain, but not one of its transitions.</summary>
    public static bool MovesNoVersion(string auditEvent) => QuestionAudit.IsQuestion(auditEvent) || PackageAudit.IsPackageEvent(auditEvent);
}
