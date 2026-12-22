using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>ADR 0026 point 31: listing suggestions by the instructions they used, from an index written at insert, and in memory for a store that has none.</summary>
public class InstructionIndexTests
{
    private static readonly Principal Sam = Principal.Human("sam").Via(Principal.Agent("agent:mcp"));

    private static int _n;

    /// <summary>The shop has two orders; each suggestion has a note of its own, so none is taken for a repeat of another.</summary>
    private static async Task<ChangeSet> Propose(Shop shop, int order, params InstructionRef[] used) =>
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("orders.hold", new { orderId = 1048 + order % 2, note = "n" + Interlocked.Increment(ref _n) }), Sam, InitiatorKind.Agent,
            options: new ProposeOptions { Instructions = used });

    private static readonly ChangeSetStatus[] All = Enum.GetValues<ChangeSetStatus>();

    [Fact]
    public async Task The_index_is_written_at_insert_and_the_filter_lists_newest_first_in_pages_by_source_and_id_any_version()
    {
        await using var shop = new Shop();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var a = await Propose(shop, 1048, new InstructionRef("lessons", "l1", 1), new InstructionRef("lessons", "l2", 1));
        var b = await Propose(shop, 1049, new InstructionRef("lessons", "l1", 2));
        var none = await Propose(shop, 1050);
        var other = await Propose(shop, 1051, new InstructionRef("rules", "l1", 1)); // another source with the same id
        Assert.IsAssignableFrom<IInstructionIndex>(store);
        Assert.Equal(4, shop.Query(db => db.Set<ChangeSetInstructionRow>().Count()));

        var q = new ChangeSetPageQuery(All, 10) with { InstructionSource = "lessons", InstructionId = "l1" };
        Assert.Equal([b.Id, a.Id], (await ChangeSetPages.ListPageAsync(store, q, default)).Select(c => c.Id)); // newest first, both versions
        Assert.Equal([a.Id], (await store.ListPageAsync(q with { InstructionId = "l2" }, default)).Select(c => c.Id));
        Assert.Empty(await store.ListPageAsync(q with { InstructionSource = "nobody" }, default));
        Assert.Equal([a.Id], (await store.ListPageAsync(q with { Limit = 1, After = ChangeSetCursor.Of(b) }, default)).Select(c => c.Id)); // keyset paging
        Assert.Equal([b.Id], (await store.ListPageAsync(q with { Limit = 1 }, default)).Select(c => c.Id));
        Assert.Equal(4, (await store.ListPageAsync(new ChangeSetPageQuery(All, 10), default)).Count); // no filter: all four, as before
        Assert.Throws<ArgumentException>(() => store.ListPageAsync(new ChangeSetPageQuery(All, 10) with { InstructionSource = "lessons" }, default).GetAwaiter().GetResult()); // half a filter
        Assert.NotEqual(none.Id, other.Id);
    }

    [Fact]
    public async Task A_store_with_no_index_is_paged_and_filtered_in_memory_by_the_helper_slow_and_not_wrong()
    {
        await using var shop = new Shop();
        var real = shop.Services.GetRequiredService<IChangeSetStore>();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++) ids.Add((await Propose(shop, 1048 + i, i % 2 == 0 ? [new InstructionRef("lessons", "l1", 1)] : [])).Id);
        var plain = Plain.Over(real);
        Assert.False(plain is IInstructionIndex);
        var q = new ChangeSetPageQuery(All, 2) with { InstructionSource = "lessons", InstructionId = "l1" };
        // The store itself ignores the filter (a custom store that does not know it): its page is wrong...
        Assert.Contains(await plain.ListPageAsync(q, default), c => c.Origin.Instructions.Count == 0);
        // ...the helper pages through it and filters, so what it returns is right, with the paging the query asks for.
        var first = await ChangeSetPages.ListPageAsync(plain, q, default);
        Assert.Equal(2, first.Count);
        Assert.All(first, c => Assert.Single(c.Origin.Instructions));
        var second = await ChangeSetPages.ListPageAsync(plain, q with { After = ChangeSetCursor.Of(first[^1]) }, default);
        Assert.Single(second);
        Assert.Equal(3, first.Concat(second).Select(c => c.Id).Distinct().Count());
        Assert.Equal((await real.ListPageAsync(q with { Limit = 10 }, default)).Select(c => c.Id), first.Concat(second).Select(c => c.Id)); // the indexed answer, the same
    }

    [Fact]
    public async Task The_in_memory_store_honours_the_filter_too()
    {
        var store = new InMemoryChangeSetStore();
        var author = Principal.Human("sam");
        ChangeSet Make(params InstructionRef[] used) => new()
        {
            Id = Guid.NewGuid(), Version = 1, Status = ChangeSetStatus.Pending, Author = author, Initiator = InitiatorKind.Human,
            Action = new ActionCall("a.b", "h", "{}", ActionCategory.Ordinary), Diff = new Diff([], []), Fingerprint = "f", RequiredApprovals = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), Origin = new ChangeSetOrigin { Instructions = used },
        };
        var (with, without) = (Make(new InstructionRef("lessons", "l1", 3)), Make());
        foreach (var cs in new[] { with, without }) await store.InsertAsync(cs, new AuditDraft(cs.Id, "Proposed", "sam", DateTimeOffset.UtcNow, "{}"), [], default);
        var q = new ChangeSetPageQuery([ChangeSetStatus.Pending], 10) with { InstructionSource = "lessons", InstructionId = "l1" };
        Assert.Equal([with.Id], (await ChangeSetPages.ListPageAsync(store, q, default)).Select(c => c.Id));
    }

    [Fact]
    public async Task A_verify_names_a_suggestion_whose_index_rows_do_not_say_what_its_json_says()
    {
        await using var shop = new Shop();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await Propose(shop, 1048, new InstructionRef("lessons", "l1", 1), new InstructionRef("lessons", "l2", 1));
        Assert.True((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
        shop.Query(db => db.Set<ChangeSetInstructionRow>().Where(r => r.InstructionId == "l2").ExecuteDelete()); // an index row lost
        var verify = await AuditVerifier.VerifyAllAsync(store, default);
        Assert.False(verify.Intact);
        Assert.Contains(verify.Problems, p => p.ChangeSetId == cs.Id && p.Text.Contains("instruction index"));
        shop.Query(db => db.Set<ChangeSetInstructionRow>().ExecuteUpdate(s => s.SetProperty(r => r.Version, 9))); // and a row that says another version
        Assert.False((await AuditVerifier.VerifyAllAsync(store, default)).Intact);
    }

    [Fact]
    public async Task Refs_that_differ_only_by_case_are_one_row_the_filter_ignores_case_and_what_cannot_be_indexed_is_not_a_false_finding_in_verify()
    {
        await using var shop = new Shop();
        var store = shop.Services.GetRequiredService<IChangeSetStore>();
        var cs = await Propose(shop, 1048, new InstructionRef("Lessons", "L1", 1), new InstructionRef("lessons", "l1", 1), new InstructionRef("lessons", "l1", 2),
            new InstructionRef("emoji", "\U0001F600", 1), new InstructionRef("lessons", "l\u00e9", 1));
        Assert.Equal([("lessons", "l1", 1), ("lessons", "l1", 2)], shop.Query(db => db.Set<ChangeSetInstructionRow>().AsEnumerable().Select(r => (r.Source, r.InstructionId, r.Version)).Order().ToList())); // lower case, once each
        var q = new ChangeSetPageQuery(All, 10) with { InstructionSource = "LESSONS", InstructionId = "L1" };
        Assert.Equal([cs.Id], (await store.ListPageAsync(q, default)).Select(c => c.Id));
        Assert.Empty(await ((IStoredCopies)store).CheckCopiesAsync([cs.Id], default)); // verify expects the same rule: the emoji and the accent are not in the index and no finding
        Assert.Equal([cs.Id], (await ChangeSetPages.ListPageAsync(Plain.Over(store), q, default)).Select(c => c.Id)); // and in memory, the same
    }

    /// <summary>A store that knows nothing of the instruction filter: it forwards everything and drops the filter from a page query.</summary>
    public class Plain : DispatchProxy
    {
        private IChangeSetStore _inner = null!;
        public static IChangeSetStore Over(IChangeSetStore inner) { var p = Create<IChangeSetStore, Plain>(); ((Plain)(object)p)._inner = inner; return p; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IChangeSetStore.ListPageAsync) && args![0] is ChangeSetPageQuery q) args[0] = q with { InstructionSource = null, InstructionId = null };
            return method.Invoke(_inner, args);
        }
    }
}
