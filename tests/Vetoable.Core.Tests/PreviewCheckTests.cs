namespace Vetoable.Core.Tests;

/// <summary>Review A-5: a preview and a proposal pass one and the same check, so neither can allow what the other refuses.</summary>
public class PreviewCheckTests
{
    public static TheoryData<string> Calls => new() { "unknown", "old-code", "revoked", "agent-outside-profile" };

    private static (ActionCall Call, Principal Author) Case(Harness h, string which) => which switch
    {
        "unknown" => (h.Domain.Refund(1, 5m) with { ActionName = "nope" }, Harness.Jordan),
        "old-code" => (h.Domain.Refund(1, 5m) with { SignatureHash = "sig-v0" }, Harness.Jordan),
        "revoked" => (h.Domain.Refund(1, 5m), Harness.Jordan.Also(_ => h.Auth.Revoked.Add("jordan"))),
        _ => (h.Domain.Refund(1, 5m), Harness.Jordan.Via(Principal.Agent("agent:other"))),
    };

    [Theory, MemberData(nameof(Calls))]
    public async Task Preview_and_propose_refuse_the_same_calls_the_same_way(string which)
    {
        var h = new Harness();
        var (call, author) = Case(h, which);
        var propose = await Record.ExceptionAsync(() => h.Service.ProposeAsync(call, author, InitiatorKind.Human));
        var preview = await Record.ExceptionAsync(() => h.Service.PreviewAsync(call, author));
        Assert.NotNull(propose);
        Assert.Equal(propose.GetType(), preview?.GetType());
        Assert.Equal(propose.Message, preview!.Message);
        Assert.Empty(h.Store.All());
    }
}

internal static class PreviewCheckExtensions
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
