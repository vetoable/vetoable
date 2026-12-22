using System.Text.Json;
using Vetoable;

namespace NorthwindOps;

/// <summary>
/// The shop's own approval rule (design v2 §1): refunds up to $500 need one approval, above $500 two. Everything else keeps
/// Vetoable's defaults. The library takes the strictest of this policy and vetoable.json's requiresApproval, which is why
/// refunds.issue declares none there.
/// <para>Register it before AddVetoable: AddVetoable adds the default policy only if none is registered yet (TryAdd).</para>
/// </summary>
public sealed class RefundApprovalPolicy : IApprovalPolicy
{
    public const decimal OneApprovalUpTo = 500m;
    private static readonly DefaultApprovalPolicy Defaults = new();

    // sandbox:begin policy
    public ApprovalRequirement For(ActionCall action, Diff diff)
    {
        if (action.ActionName != "refunds.issue") return Defaults.For(action, diff);
        var amount = JsonDocument.Parse(action.ArgumentsJson).RootElement.GetProperty("amount").GetDecimal();
        return new(amount > OneApprovalUpTo ? 2 : 1, TimeSpan.FromDays(7)); // up to $500: one approver; above: two
    }
    // sandbox:end
}
