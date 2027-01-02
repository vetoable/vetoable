namespace Vetoable;

/// <summary>Why the audit log is not intact. <see cref="Code"/> is stable (windows translate by it); <see cref="Text"/> is for people.</summary>
public sealed record AuditProblem(string Code, Guid ChangeSetId, long? Seq, string Text)
{
    public const string EntryChanged = "entry-changed", EntriesMissing = "entries-missing", EntryWithoutChange = "entry-without-change";

    /// <summary>An entry states a hash version this library does not know; a chain's version went down (ADR 0029 §1).</summary>
    public const string UnknownVersion = "unknown-version", VersionWentBack = "version-went-back";

    /// <summary>An intact chain holds an event this version does not know (a later version wrote it): the suggestion cannot be compared with it. Not tampering.</summary>
    public const string UnknownEvent = "unknown-event";

    /// <summary>The chain is intact, but the stored suggestion is not the one it describes (ADR 0029 §9): <see cref="Element"/> says which part.</summary>
    public const string SuggestionChanged = "suggestion-changed";

    /// <summary>With <see cref="SuggestionChanged"/>: one of <see cref="AuditElement"/> ("diff", "status", "approvals", "appliedDiff", "origin", ...).</summary>
    public string? Element { get; init; }
}
