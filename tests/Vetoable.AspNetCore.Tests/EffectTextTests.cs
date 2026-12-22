using Vetoable.AspNetCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>Sprint 5 sandbox: a planned email read "{{ref Refund +1}}" to people before apply.</summary>
public class EffectTextTests
{
    [Theory]
    [InlineData("Tell a@b.c about {{ref Refund +1}}: 50 back", "Tell a@b.c about the new refund: 50 back")]
    [InlineData("Order {{ref Order 10248}} changed", "Order 10248 changed")]
    [InlineData("{{ref Refund +1}} and {{ref Refund +2}}", "the new refund and the new refund 2")]
    [InlineData("no tokens here", "no tokens here")]
    public void A_placeholder_reads_as_the_row_it_names(string raw, string shown) => Assert.Equal(shown, EffectText.ForPeople(raw));
}
