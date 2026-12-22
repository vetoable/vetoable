namespace Vetoable.Sandbox.Identity;

/// <summary>The name the tamper scene forges into the audit log.</summary>
public static class BreakItNames
{
    public const string Forged = "mallory";
}

/// <summary>
/// People's names for Vetoable's windows (IVetoablePeople): "Asked by Priya Raman", "Nora Lind approved" - never the sign-in
/// ids priya, nora, marcus. The shop's three people are the same in every cell.
/// </summary>
public sealed class SandboxPeople : IVetoablePeople
{
    public Task<string?> NameAsync(Principal person, CancellationToken ct) =>
        // "mallory" is the name Try to break it's tamper writes into the log with SQL: shown as the forged name it is.
        Task.FromResult(SandboxSignIn.Find(person.Id)?.Name ?? (person.Id == BreakItNames.Forged ? "Mallory" : null));
}
