namespace Vetoable;

/// <summary>
/// A trial suggestion is never applied (ADR 0026 §5.5, the owner's decision): approving or rejecting it records a verdict only, it
/// stays as it is until it expires, and the card says "Trial: nothing will be applied". One place decides it.
/// </summary>
internal static class TrialRule
{
    public const string NoApplyText = "Trial: nothing will be applied.";

    public static bool MayApply(ChangeSet cs) => !cs.IsTrial;
}
