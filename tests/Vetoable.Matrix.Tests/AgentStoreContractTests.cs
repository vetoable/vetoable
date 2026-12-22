using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.Agent;

namespace Vetoable.Matrix.Tests;

public sealed class AgentDb(DbContextOptions<AgentDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.AddVetoableAgent();
}

/// <summary>One contract for every conversation store (memory and EF on three providers): sprint 3, ADR 0008.</summary>
[Collection("db")]
public class AgentStoreContractTests(Databases dbs)
{
    public static IEnumerable<object[]> Stores() => [["memory"], ["Sqlite"], ["Postgres"], ["SqlServer"]];

    private (IAgentConversationStore Store, IAsyncDisposable Life) Make(string kind)
    {
        if (kind == "memory") return (new InMemoryAgentConversationStore(), new ServiceCollection().BuildServiceProvider());
        var use = dbs.Fresh(Enum.Parse<Provider>(kind));
        var s = new ServiceCollection();
        s.AddDbContext<AgentDb>(o => use(o));
        s.AddVetoableAgentStore<AgentDb>();
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<AgentDb>().Database.EnsureCreated();
        return (sp.GetRequiredService<IAgentConversationStore>(), sp);
    }

    private static readonly Principal Jordan = Principal.Human("jordan").Via(Principal.Agent("agent:refunds"));

    private static AgentConversation New(string id) => new()
    {
        Id = id, Principal = Jordan,
        Messages =
        [
            new ChatMessage(ChatRole.User, "refund 5"),
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "refunds_issue", new Dictionary<string, object?> { ["orderId"] = 1048 })]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "{\"changeSetId\":\"x\"}")]),
        ],
    };

    [Theory, MemberData(nameof(Stores))]
    public async Task Saves_are_compare_and_swap_and_read_back_whole(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var c = New("c1");
        var cs = Guid.NewGuid();
        c.Proposed.Add(cs);
        c.Handled.Add("evt:1");
        Assert.True(await store.TrySaveAsync(c, 0, default));
        Assert.Equal(1, c.Version);
        Assert.False(await store.TrySaveAsync(New("c1"), 0, default)); // created twice: one wins

        var back = (await store.GetAsync("c1", default))!;
        Assert.Equal(1, back.Version);
        Assert.Equal(Jordan, back.Principal);
        Assert.Equal(3, back.Messages.Count);
        Assert.Equal("c1", back.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().CallId);
        Assert.Contains("evt:1", back.Handled);
        Assert.Equal("c1", await store.FindByChangeSetAsync(cs, default));

        back.Messages.Add(new ChatMessage(ChatRole.User, "more"));
        Assert.True(await store.TrySaveAsync(back, 1, default));
        var stale = New("c1");
        Assert.False(await store.TrySaveAsync(stale, 1, default)); // the version moved on
        Assert.Equal(0, stale.Version);
        Assert.Equal(4, (await store.GetAsync("c1", default))!.Messages.Count);
        Assert.Null(await store.GetAsync("nope", default));
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task Links_are_written_at_once_and_survive_a_lost_save(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var cs = Guid.NewGuid();
        await store.LinkAsync(cs, "c9", default);
        await store.LinkAsync(cs, "c9", default); // idempotent
        Assert.Equal("c9", await store.FindByChangeSetAsync(cs, default));
        Assert.Null(await store.FindByChangeSetAsync(Guid.NewGuid(), default));
    }

    [Theory, MemberData(nameof(Stores))]
    public async Task Of_eight_parallel_saves_of_one_version_exactly_one_wins(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        Assert.True(await store.TrySaveAsync(New("c1"), 0, default));
        var wins = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            var c = (await store.GetAsync("c1", default))!;
            c.Messages.Add(new ChatMessage(ChatRole.User, $"m{i}"));
            return await store.TrySaveAsync(c, 1, default);
        })));
        Assert.Equal(1, wins.Count(w => w));
        Assert.Equal(2, (await store.GetAsync("c1", default))!.Version);
    }
}

/// <summary>ADR 0016 §6: the list of runs, the same in memory and with EF on three providers.</summary>
[Collection("db")]
public class AgentRunListOnEveryStore(Databases dbs)
{
    private static readonly Principal Bot = Principal.Agent("agent:refunds"), Other = Principal.Agent("agent:night");
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private (IAgentConversationStore Store, IAsyncDisposable Life) Make(string kind)
    {
        if (kind == "memory") return (new InMemoryAgentConversationStore(), new ServiceCollection().BuildServiceProvider());
        var use = dbs.Fresh(Enum.Parse<Provider>(kind));
        var s = new ServiceCollection();
        s.AddDbContext<AgentDb>(o => use(o));
        s.AddVetoableAgentStore<AgentDb>();
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<AgentDb>().Database.EnsureCreated();
        return (sp.GetRequiredService<IAgentConversationStore>(), sp);
    }

    [Theory, MemberData(nameof(AgentStoreContractTests.Stores), MemberType = typeof(AgentStoreContractTests))]
    public async Task Runs_page_newest_started_first_by_person_agent_and_change(string kind)
    {
        var (store, life) = Make(kind);
        await using var _ = life;
        var proposed = Guid.NewGuid();
        var runs = new (string Id, Principal P, DateTimeOffset At)[]
        {
            ("a", Principal.Human("jordan").Via(Bot), T), ("b", Principal.Human("sara").Via(Bot), T.AddMinutes(1)),
            ("c", Bot, T.AddMinutes(2)), ("d", Principal.Human("jordan").Via(Other), T.AddMinutes(3)), ("e", Principal.Human("jordan").Via(Bot), T.AddMinutes(3)),
        };
        foreach (var (id, p, at) in runs)
        {
            var c = new AgentConversation { Id = id, Principal = p, CreatedAtUtc = at, UpdatedAtUtc = at, Kind = id == "c" ? AgentRunKinds.Trigger : AgentRunKinds.Chat };
            if (id == "b") c.Proposed.Add(proposed);
            Assert.True(await store.TrySaveAsync(c, 0, default));
        }
        List<string> Ids(IReadOnlyList<AgentConversation> l) => l.Select(c => c.Id).ToList();
        Assert.Equal(["d", "e", "c", "b", "a"], Ids(await store.ListAsync(new AgentRunQuery(10), default))); // a tie on the time: by id
        var first = await store.ListAsync(new AgentRunQuery(2), default);
        Assert.Equal(["c", "b"], Ids(await store.ListAsync(new AgentRunQuery(2, new AgentRunCursor(first[^1].CreatedAtUtc, first[^1].Id)), default)));
        Assert.Equal(["d", "e", "a"], Ids(await store.ListAsync(new AgentRunQuery(10, Subject: Principal.Human("jordan")), default)));
        Assert.Equal(["d", "e", "a"], Ids(await store.ListAsync(new AgentRunQuery(10, Subject: Principal.Human("jordan").Via(Other)), default))); // the subject counts
        Assert.Empty(await store.ListAsync(new AgentRunQuery(10, Subject: Bot), default)); // the agent alone acts for nobody
        Assert.Equal(["d"], Ids(await store.ListAsync(new AgentRunQuery(10, AgentId: "agent:night"), default)));
        Assert.Equal(["b"], Ids(await store.ListAsync(new AgentRunQuery(10, ChangeSetId: proposed), default)));
        Assert.Equal(["c"], Ids(await store.ListAsync(new AgentRunQuery(10, Kind: AgentRunKinds.Trigger), default)));
        Assert.Equal(["d", "e"], Ids(await store.ListAsync(new AgentRunQuery(2, Kind: AgentRunKinds.Chat), default))); // in the query: a full page
        var c2 = (await store.GetAsync("c", default))!;
        Assert.Equal((AgentRunKinds.Trigger, T.AddMinutes(2)), (c2.Kind, c2.CreatedAtUtc));
        c2.UpdatedAtUtc = T.AddHours(1);
        Assert.True(await store.TrySaveAsync(c2, c2.Version, default));
        Assert.Equal(T.AddHours(1), (await store.ListAsync(new AgentRunQuery(10, AgentId: "agent:refunds"), default)).Single(r => r.Id == "c").UpdatedAtUtc);
    }
}
