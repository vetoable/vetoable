using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.Agent.Tests;

public sealed class AgentStoreDb(DbContextOptions<AgentStoreDb> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b) => b.AddVetoableAgent();
}

/// <summary>
/// ADR 0008, ADR 0016 §6: the conversation store in the app's database, on SQLite - compare-and-swap saves read back whole, the
/// links from a change to its conversation, and the list of runs. (The same on PostgreSQL and SQL Server is in the matrix.)
/// </summary>
public class AgentStoreOnSqliteTests
{
    private sealed class Life(ServiceProvider sp, SqliteConnection keep) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { await sp.DisposeAsync(); await keep.DisposeAsync(); }
    }

    private static (IAgentConversationStore Store, IAsyncDisposable Life) Make()
    {
        var cs = $"DataSource=file:agents-{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keep = new SqliteConnection(cs);
        keep.Open();
        var s = new ServiceCollection();
        s.AddDbContext<AgentStoreDb>(o => o.UseSqlite(cs));
        s.AddVetoableAgentStore<AgentStoreDb>();
        var sp = s.BuildServiceProvider();
        using (var scope = sp.CreateScope()) scope.ServiceProvider.GetRequiredService<AgentStoreDb>().Database.EnsureCreated();
        return (sp.GetRequiredService<IAgentConversationStore>(), new Life(sp, keep));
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

    [Fact]
    public async Task The_trial_mark_of_a_conversation_is_kept_with_it_and_a_save_that_would_change_it_finds_nothing_to_save()
    {
        var (store, life) = Make();
        await using var _ = life;
        var trial = new AgentConversation { Id = "t1", Principal = Jordan, Messages = [new ChatMessage(ChatRole.User, "rehearse")], IsTrial = true, CreatedAtUtc = DateTimeOffset.UtcNow };
        Assert.True(await store.TrySaveAsync(trial, 0, default));
        var read = (await store.GetAsync("t1", default))!;
        Assert.True(read.IsTrial);
        var flipped = new AgentConversation { Id = "t1", Principal = Jordan, Messages = read.Messages, IsTrial = false, Version = read.Version, CreatedAtUtc = read.CreatedAtUtc };
        Assert.False(await store.TrySaveAsync(flipped, read.Version, default)); // refused: the mark is the one it started with
        Assert.True((await store.GetAsync("t1", default))!.IsTrial);
        read.Messages.Add(new ChatMessage(ChatRole.Assistant, "ok"));
        Assert.True(await store.TrySaveAsync(read, read.Version, default)); // an ordinary save goes on
        Assert.True((await store.GetAsync("t1", default))!.IsTrial);
        var ordinary = new AgentConversation { Id = "r1", Principal = Jordan, Messages = [new ChatMessage(ChatRole.User, "hi"), new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c9", System.Text.Json.JsonSerializer.SerializeToElement(new { isTrial = true }))])], CreatedAtUtc = DateTimeOffset.UtcNow }; // a tool result that says isTrial is not the conversation's mark
        Assert.True(await store.TrySaveAsync(ordinary, 0, default));
        var again = (await store.GetAsync("r1", default))!;
        Assert.False(again.IsTrial);
        again.Messages.Add(new ChatMessage(ChatRole.Assistant, "ok"));
        Assert.True(await store.TrySaveAsync(again, again.Version, default)); // and an ordinary one is unaffected
    }

    [Fact]
    public async Task Saves_are_compare_and_swap_and_read_back_whole()
    {
        var (store, life) = Make();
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

    [Fact]
    public async Task Links_are_written_at_once_and_survive_a_lost_save()
    {
        var (store, life) = Make();
        await using var _ = life;
        var cs = Guid.NewGuid();
        await store.LinkAsync(cs, "c9", default);
        await store.LinkAsync(cs, "c9", default); // idempotent
        Assert.Equal("c9", await store.FindByChangeSetAsync(cs, default));
        Assert.Null(await store.FindByChangeSetAsync(Guid.NewGuid(), default));
    }

    private static readonly Principal Bot = Principal.Agent("agent:refunds"), Other = Principal.Agent("agent:night");
    private static readonly DateTimeOffset T = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Runs_page_newest_started_first_by_person_agent_and_change()
    {
        var (store, life) = Make();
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

    [Fact]
    public void The_tables_are_vetoables_own_and_saves_are_versioned()
    {
        using var db = new AgentStoreDb(new DbContextOptionsBuilder<AgentStoreDb>().UseSqlite("DataSource=:memory:").Options);
        var conversations = db.Model.FindEntityType(typeof(AgentConversationRow))!;
        var links = db.Model.FindEntityType(typeof(AgentChangeSetLink))!;
        Assert.Equal(("VetoableAgentConversations", "VetoableAgentChangeSetLinks"), (conversations.GetTableName(), links.GetTableName()));
        Assert.All(new[] { conversations, links }, t => Assert.NotNull(t.FindAnnotation(Vetoable.EntityFrameworkCore.VetoableModelBuilderExtensions.InternalAnnotation)));
        Assert.True(conversations.FindProperty("Version")!.IsConcurrencyToken);
        Assert.Equal((200, 256, 16, 200, 16), (conversations.FindProperty("Id")!.GetMaxLength(), conversations.FindProperty("SubjectId")!.GetMaxLength(),
            conversations.FindProperty("SubjectKind")!.GetMaxLength(), conversations.FindProperty("AgentId")!.GetMaxLength(), conversations.FindProperty("Kind")!.GetMaxLength()));
        Assert.Equal(["CreatedAtTicks", "SubjectId,CreatedAtTicks"], conversations.GetIndexes().Select(i => string.Join(",", i.Properties.Select(p => p.Name))).Order());
        Assert.Equal((200, "ChangeSetId"), (links.FindProperty("ConversationId")!.GetMaxLength(), links.FindPrimaryKey()!.Properties.Single().Name));
    }
}
