using Microsoft.EntityFrameworkCore;
using NorthwindOps;
using Vetoable.EntityFrameworkCore;
using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>The complaint form. Amount is the SPA's name; AskedRefund is accepted too.</summary>
public sealed record ComplaintRequest(int OrderId, decimal? Amount, string Text, decimal? AskedRefund = null, int? OrderLineId = null)
{
    public decimal Asked => Amount ?? AskedRefund ?? 0m;
}
public sealed record ComplaintAccepted(int ComplaintId);

/// <summary>
/// POST /sandbox/complaints: the same call the shop's own complaint form makes, ComplaintService.File. Saving the complaint
/// enqueues "trigger:complaint" in the same transaction; the cell's dispatcher delivers it and the assistant starts.
/// </summary>
public static class Complaints
{
    /// <summary>The trigger row ComplaintService.File just saved in this context: its id names the assistant's run.</summary>
    public static string TriggerRowId(OpsContext db) =>
        db.ChangeTracker.Entries<OutboxRow>().Select(e => e.Entity).Last(o => o.Kind == "trigger:complaint").Id;

    /// <summary>Validates and files; returns the complaint and the run it starts, or a problem for the visitor.</summary>
    /// <param name="question">A question (contact details): no money is asked, so the amount is 0 and no refund will be proposed.</param>
    public static async Task<(int ComplaintId, Task<RunOutcome> Run)> FileAsync(Cell cell, ComplaintRequest body, SandboxLimits limits, CancellationToken ct, bool question = false)
    {
        if (string.IsNullOrWhiteSpace(body.Text) || body.Text.Length > limits.MaxComplaintLength)
            throw new SandboxProblem(StatusCodes.Status400BadRequest, $"A complaint is 1 to {limits.MaxComplaintLength} characters.");
        if (question ? body.Asked != 0 : body.Asked <= 0 || body.Asked > limits.MaxAmount)
            throw new SandboxProblem(StatusCodes.Status400BadRequest, $"The amount is more than $0.00 and at most {Money.Usd(limits.MaxAmount)}.");
        await using var scope = cell.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsContext>();
        int id;
        try { id = await scope.ServiceProvider.GetRequiredService<ComplaintService>().File(body.OrderId, body.Asked, body.Text.Trim(), ct, body.OrderLineId); }
        catch (BusinessRuleException ex) { throw new SandboxProblem(StatusCodes.Status422UnprocessableEntity, ex.Message); }
        var run = cell.Agent.Expect(TriggerRowId(db), id, body.OrderId, body.Asked);
        cell.Feed.Add("customer", "complained", body.Text.Trim(), i => i with { ComplaintId = id, OrderId = body.OrderId, Amount = body.Asked });
        cell.Nudge();
        return (id, run);
    }
}

/// <summary>A refusal written for the visitor; answered as ProblemDetails.</summary>
public sealed class SandboxProblem(int status, string detail) : Exception(detail)
{
    public int Status { get; } = status;
}
