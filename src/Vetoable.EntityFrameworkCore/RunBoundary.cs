namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// Work that is Vetoable's own while a run is open (ADR 0029 §8): the host's authorizer, asked again inside the apply
/// transaction. The run's marker is put aside for that call only, so the guards of ADR 0018 do not take it for the action;
/// nothing else on the flow is touched. Internal, in no container, and it refuses while the action itself is still running:
/// an action has no way to step out of its own run through it.
/// </summary>
internal static class RunBoundary
{
    public static async Task<bool> OutsideAsync(Func<Task<bool>> work)
    {
        VetoableRun.LeaveAfterTheAction(); // an async method's own change: the caller's flow still carries the run
        return await work();
    }
}
