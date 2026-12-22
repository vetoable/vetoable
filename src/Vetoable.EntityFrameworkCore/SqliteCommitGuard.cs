using System.Reflection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// SQLite has no command diagnostics, so a raw COMMIT on the run's own connection would end the run's transaction unseen
/// (final review 2, K2). SQLite's own commit hook turns any commit during the action into a rollback and flags the run.
/// Bound through reflection to SQLitePCLRaw (what Microsoft.Data.Sqlite uses), so Vetoable needs no SQLite dependency.
/// </summary>
internal static class SqliteCommitGuard
{
    private static readonly Type? Raw = Type.GetType("SQLitePCL.raw, SQLitePCLRaw.core");
    private static readonly Type? CommitDelegate = Type.GetType("SQLitePCL.delegate_commit, SQLitePCLRaw.core");
    private static readonly MethodInfo? Hook = Raw?.GetMethods().FirstOrDefault(m => m.Name == "sqlite3_commit_hook" && m.GetParameters().Length == 3);

    public static IDisposable? Install(VetoableRun run)
    {
        if (Hook is null || CommitDelegate is null || run.Connection.GetType().FullName != "Microsoft.Data.Sqlite.SqliteConnection") return null;
        var handle = run.Connection.GetType().GetProperty("Handle")?.GetValue(run.Connection);
        if (handle is null) return null;
        var target = new Target(run);
        var callback = Delegate.CreateDelegate(CommitDelegate, target, typeof(Target).GetMethod(nameof(Target.OnCommit))!);
        Hook.Invoke(null, [handle, callback, null]);
        return new Remove(handle, target);
    }

    private sealed class Target(VetoableRun run)
    {
        public bool Removed;
        public int OnCommit(object? _)
        {
            if (Removed || run.RunnerOwnsTransaction) return 0;
            run.CommitAttempted = true;
            return 1; // non-zero: SQLite rolls back instead of committing
        }
    }

    private sealed class Remove(object handle, Target target) : IDisposable
    {
        public void Dispose()
        {
            target.Removed = true;
            try { Hook!.Invoke(null, [handle, null, null]); }
            catch (TargetInvocationException ex) when (ex.InnerException is ObjectDisposedException) { } // the connection closed: the hook went with it
        }
    }
}
