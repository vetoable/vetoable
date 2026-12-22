using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;
using static Vetoable.AspNetCore.Tests.QuestionKit;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0023's failure matrix, the rows a test can hold.</summary>
public class QuestionFailureTests
{
    /// <summary>A store that fails as told, around the shop's own.</summary>
    private sealed class Flaky(IQuestionStore inner) : IQuestionStore
    {
        public bool AskFails, AnswerFails;
        public Task<(Question Question, bool Inserted)> AskAsync(Question q, AuditDraft a, CancellationToken ct) =>
            AskFails ? throw new InvalidOperationException("the database is down") : inner.AskAsync(q, a, ct);
        public Task<bool> AnswerAsync(Question q, AuditDraft a, CancellationToken ct) => AnswerFails ? throw new InvalidOperationException("down") : inner.AnswerAsync(q, a, ct);
        public Task<Question?> GetAsync(Guid id, CancellationToken ct) => inner.GetAsync(id, ct);
        public Task<IReadOnlyList<Question>> ListAsync(Guid c, int after, int limit, CancellationToken ct) => inner.ListAsync(c, after, limit, ct);
        public Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> CountsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => inner.CountsAsync(ids, ct);
    }

    private static (WebShop Shop, Flaky Store) FlakyShop(ExplainModel model)
    {
        Flaky? flaky = null;
        var shop = Shop(model, more: b => b.Services.AddSingleton<IQuestionStore>(sp =>
            flaky = new Flaky(ActivatorUtilities.CreateInstance<Vetoable.EntityFrameworkCore.EfQuestionStore<Vetoable.EntityFrameworkCore.Tests.ShopDb>>(sp))));
        _ = shop.Services.GetRequiredService<IQuestionStore>();
        return (shop, flaky!);
    }

    [Fact]
    public async Task The_store_down_when_asking_is_503_with_nothing_stored_and_no_audit_entry()
    {
        var model = new ExplainModel();
        var (shop, store) = FlakyShop(model);
        await using var _ = shop;
        var cs = await Propose(shop);
        store.AskFails = true;
        var (status, problem, _) = await Ask(shop, "priya", cs.Id, "why?");
        Assert.Equal((503, "unavailable"), (status, problem.GetProperty("code").GetString()));
        Assert.Empty(model.Calls);
        Assert.DoesNotContain(await shop.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(cs.Id, default), e => e.Event == QuestionAudit.Asked);
    }

    [Fact]
    public async Task The_store_down_when_saving_the_answer_leaves_the_question_interrupted()
    {
        var (shop, store) = FlakyShop(new ExplainModel());
        await using var _ = shop;
        var cs = await Propose(shop);
        store.AnswerFails = true;
        var (status, turn, _) = await Ask(shop, "priya", cs.Id, "why?");
        Assert.Equal((200, "interrupted"), (status, turn.GetProperty("answerState").GetString())); // the answer was not kept: ask again
        Assert.Equal("answering", (await Thread(shop, "priya", cs.Id))[0].GetProperty("answerState").GetString()); // until its time is up
    }

    [Fact]
    public async Task A_model_that_fails_or_is_too_slow_or_too_long_is_a_failed_turn_that_counts()
    {
        var model = new ExplainModel { Script = _ => throw new HttpRequestException("model down") };
        await using var shop = Shop(model, new AgentQuestionLimits { MaxDuration = TimeSpan.FromMilliseconds(300), MaxPerPersonPerHour = 100 });
        var cs = await Propose(shop);
        var (_, failed, _) = await Ask(shop, "priya", cs.Id, "why?");
        Assert.Equal("failed", failed.GetProperty("answerState").GetString());
        (model.Script, model.Delay) = (_ => ExplainModel.Say("late"), TimeSpan.FromMilliseconds(1500));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var slow = (await Ask(shop, "priya", cs.Id, "slow?")).Body;
        Assert.Equal("failed", slow.GetProperty("answerState").GetString());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.2), watch.Elapsed.ToString()); // cut at the limit, not when the model is done
        model.Delay = TimeSpan.Zero;
        model.Script = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "long")) { Usage = new UsageDetails { OutputTokenCount = 801 } };
        Assert.Equal("failed", (await Ask(shop, "priya", cs.Id, "long?")).Body.GetProperty("answerState").GetString());
        Assert.Equal(800, model.Calls[^1].Options!.MaxOutputTokens);
        model.Script = _ => ExplainModel.Say("  ");
        Assert.Equal("failed", (await Ask(shop, "priya", cs.Id, "empty?")).Body.GetProperty("answerState").GetString()); // no words is no answer
        var card = (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, $"{Q}/{cs.Id}")).Body;
        Assert.Equal(4, card.GetProperty("questionCount").GetInt32()); // failed ones count toward the limit
    }

    [Fact]
    public async Task The_question_text_goes_through_the_value_safety_net_and_the_decider_line_counts_questions()
    {
        await using var shop = Shop(new ExplainModel());
        var cs = await Propose(shop);
        await Ask(shop, "priya", cs.Id, "Is Sam a good customer?");
        await Ask(shop, "priya", cs.Id, "And the amount?");
        Assert.Equal("Is *** a good customer?", (await Thread(shop, "marcus", cs.Id))[0].GetProperty("text").GetString());
        await shop.Services.GetRequiredService<ChangeSetService>().ApproveAsync(cs.Id, Principal.Human("priya"));
        var card = (await shop.Http(shop.Token("marcus")).Send(HttpMethod.Get, $"{Q}/{cs.Id}")).Body;
        Assert.Equal(2, card.GetProperty("decisions")[0].GetProperty("askedQuestions").GetInt32()); // "Priya approved · asked 2 questions"
    }
}
