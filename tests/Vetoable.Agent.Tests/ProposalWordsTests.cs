using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.Agent.Tests;

/// <summary>
/// ADR 0013, ADR 0020 §3: the words a person and a model read about a proposal - the chat bubble before "submit", and why a
/// proposing call may not run now. Product text, so pinned exactly; the window counts a proposal until it is a full window old.
/// </summary>
public class ProposalWordsTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly Principal Sam = Principal.Human("sam").Via(Principal.Agent("agent:assistant"));

    [Fact]
    public void The_chat_bubble_lists_each_field_what_is_hidden_and_what_follows()
    {
        var preview = new ProposalPreview("orders.hold", "Put an order on hold",
            [new EntityChange("Order", "7", ChangeKind.Modified, [new("Status", "Open", "Held"), new("Note", null, "VIP")]),
             new EntityChange("Refund", "+1", ChangeKind.Added, [new("Amount", "5", null)])],
            true, ["email: Refund for the new refund", "sms"]);
        Assert.Equal("Put an order on hold\n- Order 7: Status Open → Held\n- Order 7: Note — → VIP\n- Refund +1: Amount 5 → —"
                     + "\n- (and changes to records you may not see)\nThen: email: Refund for the new refund; sms", preview.ToString());
        Assert.Equal("orders.hold\n", new ProposalPreview("orders.hold", null, [], false, []).ToString());
    }

    [Theory]
    [InlineData(60, "hour")]
    [InlineData(120, "2 hours")]
    [InlineData(90, "90 minutes")]
    [InlineData(30, "30 minutes")]
    public void A_full_window_refuses_the_next_proposal_in_words_the_model_can_act_on(int minutes, string window)
    {
        var clock = new Clock();
        var limits = new AgentLimits { MaxProposalsPerAgent = 2, ProposalWindow = TimeSpan.FromMinutes(minutes) };
        var proposals = new AgentProposals(new ServiceCollection().BuildServiceProvider(), clock);
        Assert.Null(proposals.Refusal(Sam, limits, 0, "orders_hold"));
        proposals.Counted(Sam);
        proposals.Counted(Principal.Agent("agent:assistant")); // the same agent, acting alone
        Assert.Equal($"This assistant already proposed 2 changes in the last {window}: wait, or ask a person to look at what is waiting.",
            proposals.Refusal(Principal.Human("priya").Via(Principal.Agent("agent:assistant")), limits, 0, "orders_hold"));
        Assert.Null(proposals.Refusal(Principal.Human("sam").Via(Principal.Agent("agent:other")), limits, 0, "orders_hold"));

        clock.Now += TimeSpan.FromMinutes(minutes) - TimeSpan.FromTicks(1);
        Assert.NotNull(proposals.Refusal(Sam, limits, 0, "orders_hold"));
        clock.Now += TimeSpan.FromTicks(1); // a full window old: no longer counted
        Assert.Null(proposals.Refusal(Sam, limits, 0, "orders_hold"));
    }

    [Fact]
    public void A_run_may_propose_up_to_its_limit()
    {
        var proposals = new AgentProposals(new ServiceCollection().BuildServiceProvider(), new Clock());
        var limits = new AgentLimits { MaxProposalsPerRun = 3 };
        Assert.Null(proposals.Refusal(Sam, limits, 2, "orders_hold"));
        Assert.Equal("At most 3 changes per run: ask the person before proposing more.", proposals.Refusal(Sam, limits, 3, "orders_hold"));
        Assert.Equal("agent:assistant", AgentProposals.AgentOf(Sam));
        Assert.Equal("agent:x", AgentProposals.AgentOf(Principal.Agent("agent:x")));
    }
}
