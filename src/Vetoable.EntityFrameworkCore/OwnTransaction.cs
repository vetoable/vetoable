using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The app's own transaction inside a run (ADR 0019 §5). EF refuses a second BeginTransaction on the run's connection before
/// any interceptor runs, so there is nothing to turn into a savepoint: the runner recognises exactly that refusal and says
/// what to change instead of EF's text.
/// </summary>
internal static class OwnTransaction
{
    /// <summary>EF's "already in a transaction", while the run's transaction is the context's current one.</summary>
    public static bool Is(Exception ex, DbContext ctx, IDbContextTransaction run)
    {
        if (!ReferenceEquals(ctx.Database.CurrentTransaction, run)) return false;
        for (Exception? e = ex; e is not null; e = e.InnerException)
            if (e is InvalidOperationException && e.Message == Microsoft.EntityFrameworkCore.Diagnostics.RelationalStrings.TransactionAlreadyStarted) return true;
        return false;
    }

    public static VetoablePeopleOnlyException Refusal(string action) => new(
        $"{action} opens its own transaction (BeginTransaction). Vetoable's run owns the transaction: remove it from the action's path "
        + "or open one only when Database.CurrentTransaction == null. Send messages after commit through the outbox.");
}
