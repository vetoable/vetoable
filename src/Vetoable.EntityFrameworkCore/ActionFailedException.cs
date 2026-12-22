using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// The app's own code threw out of an action in a dry run (a business or framework exception that is none of Vetoable's). The caller reads
/// that it failed and where to look, never the exception's message, type or stack: those are in the log (and in <see cref="Exception.InnerException"/>,
/// which no endpoint reads).
/// </summary>
public sealed class ActionFailedException(string action, Exception inner)
    : VetoableException(AgentView.GenericError) // "The action failed. People can see the details in the log.": the same for people and agents
{
    public new Exception InnerException { get; } = inner;

    /// <summary>An error of the app's code, not Vetoable's refusal, a rule of the app's own (BusinessRuleException), a cancellation, the database or a transient failure.</summary>
    internal static bool IsTheApps(Exception ex) =>
        ex is not (VetoableException or BusinessRuleException or OperationCanceledException or DbUpdateException or DbException)
        && !TransientFailures.IsTransient(ex);
}
