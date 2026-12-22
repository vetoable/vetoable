using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.Mcp;

namespace Vetoable.Matrix.Tests;

/// <summary>Read-only for assistants, by its attribute.</summary>
[AgentReadOnly]
public class Bill
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public List<BillTag> Tags { get; set; } = [];
    public List<Drawer> Drawers { get; set; } = [];
}

/// <summary>A class derived from a read-only one: its rows are rows of <see cref="Bill"/>.</summary>
public sealed class CreditBill : Bill
{
    public string? Why { get; set; }
}

/// <summary>An ordinary entity with one read-only field, linked to bills through a table without a class of its own.</summary>
public sealed class BillTag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    [AgentReadOnly] public string? Code { get; set; }
    public List<Bill> Bills { get; set; } = [];
}

/// <summary>Read-only and hidden, both by vetoable.json: an assistant is never told it exists.</summary>
public sealed class Vault
{
    public int Id { get; set; }
    public decimal Total { get; set; }
}

/// <summary>Hidden from assistants and not read-only, linked to bills through a table EF names itself: "BillDrawer".</summary>
public sealed class Drawer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Bill> Bills { get; set; } = [];
}

/// <summary>An ordinary entity; one test declares it read-only after a suggestion was made.</summary>
public sealed class Memo
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
}

public sealed class BillsDb(DbContextOptions<BillsDb> o) : DbContext(o)
{
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<CreditBill> CreditBills => Set<CreditBill>();
    public DbSet<BillTag> Tags => Set<BillTag>();
    public DbSet<Vault> Vaults => Set<Vault>();
    public DbSet<Memo> Memos => Set<Memo>();
    public DbSet<Drawer> Drawers => Set<Drawer>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        foreach (var t in new[] { typeof(Bill), typeof(BillTag), typeof(Vault), typeof(Memo), typeof(Drawer) }) b.Entity(t).Property("Id").ValueGeneratedNever();
        b.Entity<Bill>().HasMany(x => x.Tags).WithMany(x => x.Bills).UsingEntity("BillLink");
    }
}

/// <summary>The app's own methods: each is an ordinary action that a person or an assistant may ask for.</summary>
public sealed class BillActions(BillsDb db)
{
    [AgentAction("bills.change")]
    public async Task Change(int id, decimal amount, CancellationToken ct)
    {
        (await db.Bills.SingleAsync(b => b.Id == id, ct)).Amount = amount;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("bills.create")]
    public async Task Create(int id, decimal amount, CancellationToken ct)
    {
        db.Bills.Add(new Bill { Id = id, Amount = amount });
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("bills.delete")]
    public async Task Delete(int id, CancellationToken ct)
    {
        db.Bills.Remove(await db.Bills.SingleAsync(b => b.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("bills.explain_credit")]
    public async Task ExplainCredit(int id, string why, CancellationToken ct)
    {
        (await db.CreditBills.SingleAsync(b => b.Id == id, ct)).Why = why;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("bills.tag")]
    public async Task Tag(int id, int tagId, CancellationToken ct)
    {
        (await db.Bills.Include(b => b.Tags).SingleAsync(b => b.Id == id, ct)).Tags.Add(await db.Tags.SingleAsync(t => t.Id == tagId, ct));
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("bills.untag")]
    public async Task Untag(int id, int tagId, CancellationToken ct)
    {
        var bill = await db.Bills.Include(b => b.Tags).SingleAsync(b => b.Id == id, ct);
        bill.Tags.Remove(bill.Tags.Single(t => t.Id == tagId));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Links a bill to a drawer: a row of the link table between them.</summary>
    [AgentAction("bills.file")]
    public async Task File(int id, int drawerId, CancellationToken ct)
    {
        (await db.Bills.Include(b => b.Drawers).SingleAsync(b => b.Id == id, ct)).Drawers.Add(await db.Drawers.SingleAsync(d => d.Id == drawerId, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Writes an ordinary entity and, beside it, a read-only one.</summary>
    [AgentAction("memos.write_and_round_bill")]
    public async Task WriteAndRoundBill(int id, string text, int billId, CancellationToken ct)
    {
        (await db.Memos.SingleAsync(m => m.Id == id, ct)).Text = text;
        var bill = await db.Bills.SingleAsync(b => b.Id == billId, ct);
        bill.Amount = Math.Round(bill.Amount);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Reads a read-only entity and writes an ordinary one: reading is what read-only is for.</summary>
    [AgentAction("memos.write_about_bill")]
    public async Task WriteAboutBill(int id, int billId, CancellationToken ct)
    {
        var bill = await db.Bills.SingleAsync(b => b.Id == billId, ct);
        (await db.Memos.SingleAsync(m => m.Id == id, ct)).Text = $"Bill {bill.Id} is {bill.Amount:0.00}";
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("memos.write")]
    public async Task Write(int id, string text, CancellationToken ct)
    {
        (await db.Memos.SingleAsync(m => m.Id == id, ct)).Text = text;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Writes a read-only field of an ordinary entity: the app's own rule, not a direct edit.</summary>
    [AgentAction("tags.recode")]
    public async Task Recode(int id, string code, CancellationToken ct)
    {
        (await db.Tags.SingleAsync(t => t.Id == id, ct)).Code = code;
        await db.SaveChangesAsync(ct);
    }

    [AgentAction("vaults.add")]
    public async Task AddToVault(int id, decimal amount, CancellationToken ct)
    {
        (await db.Vaults.SingleAsync(v => v.Id == id, ct)).Total += amount;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// ADR 0033 on every provider: an entity declared read-only is never created, changed or deleted by an assistant's suggestion,
/// whatever action of the app the suggestion runs - at propose and again at apply. People's own suggestions are not affected.
/// </summary>
[Collection("db")]
public class ReadOnlyForAssistantsOnEveryProvider(Databases dbs)
{
    private static readonly Principal Jordan = Principal.Human("jordan"), Priya = Principal.Human("priya");
    private static readonly Principal ViaAssistant = Jordan.Via(Principal.Agent("agent:assistant"));
    private const string Json = """{ "entities": { "Vault": { "readOnly": true, "hidden": true }, "Drawer": { "hidden": true } } }""";
    private const string MemoReadOnlyToo = """{ "entities": { "Vault": { "readOnly": true, "hidden": true }, "Drawer": { "hidden": true }, "Memo": { "readOnly": true } } }""";

    private static MatrixApp<BillsDb> Start(Action<DbContextOptionsBuilder> use, string json = Json, bool create = true, Action<IServiceCollection>? more = null) =>
        new(use, v => { v.AddActions<BillActions>(); v.UseJson(json); },
            s => { s.AddScoped<BillActions>(); more?.Invoke(s); },
            db =>
            {
                db.Bills.Add(new Bill { Id = 1, Amount = 100.4m });
                db.Bills.Add(new Bill { Id = 2, Amount = 20, Tags = [new BillTag { Id = 9, Name = "paid", Code = "P" }] });
                db.CreditBills.Add(new CreditBill { Id = 3, Amount = -5 });
                db.Tags.Add(new BillTag { Id = 8, Name = "late", Code = "L" });
                db.Vaults.Add(new Vault { Id = 1, Total = 1000 });
                db.Drawers.Add(new Drawer { Id = 4, Name = "audit 2026" });
                db.Memos.Add(new Memo { Id = 1, Text = "old" });
            }, create) { DropOnDispose = create };

    private MatrixApp<BillsDb> Start(Provider p) => Start(dbs.Fresh(p));

    private static string State(BillsDb db)
    {
        var bills = db.Bills.Include(b => b.Tags).AsNoTracking().OrderBy(b => b.Id).ToList();
        return string.Join(" | ", string.Join(",", bills.Select(b => $"{b.Id}={b.Amount}")),
            string.Join(",", bills.SelectMany(b => b.Tags.OrderBy(t => t.Id).Select(t => $"{b.Id}-{t.Id}"))),
            string.Join(",", bills.OfType<CreditBill>().Select(b => b.Why ?? "-")), db.Vaults.Single().Total, db.Memos.Single().Text);
    }

    public static TheoryData<Provider, string, object> WritesOfABill()
    {
        var data = new TheoryData<Provider, string, object>();
        foreach (var p in Databases.Providers)
        {
            data.Add(p, "bills.change", new { id = 1, amount = 1m });                              // a row changed
            data.Add(p, "bills.create", new { id = 7, amount = 1m });                              // a row created
            data.Add(p, "bills.delete", new { id = 1 });                                           // a row deleted
            data.Add(p, "bills.explain_credit", new { id = 3, why = "goodwill" });                 // a row of a derived class
            data.Add(p, "memos.write_and_round_bill", new { id = 1, text = "new", billId = 1 });   // beside a row of an ordinary entity
        }
        return data;
    }

    [Theory, MemberData(nameof(WritesOfABill))]
    public async Task An_assistants_suggestion_that_writes_a_read_only_entity_is_refused_by_name_and_a_persons_is_made(Provider p, string action, object args)
    {
        await using var app = Start(p);
        var before = app.Query(State);
        // A person through an assistant; and a suggestion the caller says an agent started, whoever its author is.
        foreach (var (author, initiator) in new[] { (ViaAssistant, InitiatorKind.Agent), (ViaAssistant, InitiatorKind.Event), (ViaAssistant, InitiatorKind.Human), (Jordan, InitiatorKind.Agent) })
        {
            var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => app.Propose(action, args, author, initiator));
            Assert.Equal("An assistant may not change Bill: it is read-only for assistants. A person can ask for this change themselves.", refused.Message);
        }
        // What an assistant's chat shows before "submit" (ADR 0013) is refused the same way.
        await Assert.ThrowsAsync<VetoableForbiddenException>(() => app.Vetoable.PreviewAsync(app.Actions.Call(action, args), ViaAssistant));
        Assert.Empty(await app.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default)); // nothing was stored
        Assert.Equal(before, app.Query(State));

        // The person asks for the same change themselves: a suggestion like any other, applied when it is approved.
        var own = await app.Propose(action, args, Jordan);
        var done = await app.Vetoable.ApproveAsync(own.Id, Priya);
        Assert.True(done.Status == ChangeSetStatus.Applied, $"{done.Status}: {done.StatusReason}");
        Assert.NotEqual(before, app.Query(State));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_link_with_a_read_only_entity_at_one_end_is_not_added_or_removed_by_an_assistant(Provider p)
    {
        await using var app = Start(p);
        var before = app.Query(State);
        foreach (var (action, args) in new (string, object)[] { ("bills.tag", new { id = 1, tagId = 8 }), ("bills.untag", new { id = 2, tagId = 9 }) })
        {
            var refused = await Assert.ThrowsAsync<VetoableForbiddenException>(() => app.Propose(action, args, ViaAssistant, InitiatorKind.Agent));
            Assert.Equal("An assistant may not change what Bill is linked to (BillLink): Bill is read-only for assistants. A person can ask for this change themselves.", refused.Message);
        }
        Assert.Equal(before, app.Query(State));
        var own = await app.Propose("bills.tag", new { id = 1, tagId = 8 }, Jordan);
        Assert.Equal("BillLink", own.Diff.Changes.Single().Entity);
        Assert.Equal(ChangeSetStatus.Applied, (await app.Vetoable.ApproveAsync(own.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_link_whose_other_end_is_hidden_is_refused_without_a_name_that_gives_the_hidden_entity_away(Provider p)
    {
        // Bill is read-only and the assistant may know it. Drawer is hidden, and the link table is "BillDrawer": its name tells there
        // is a Drawer. The sentence names both for people; the assistant gets the generic words.
        await using var app = Start(p);
        var refused = await Assert.ThrowsAsync<VetoablePeopleOnlyException>(() => app.Propose("bills.file", new { id = 1, drawerId = 4 }, ViaAssistant, InitiatorKind.Agent));
        Assert.Equal("An assistant may not change what Bill is linked to (BillDrawer): Bill is read-only for assistants. A person can ask for this change themselves.", refused.Message);
        Assert.DoesNotContain("Drawer", AgentView.SafeError(refused));
        await Assert.ThrowsAsync<VetoablePeopleOnlyException>(() => app.Vetoable.PreviewAsync(app.Actions.Call("bills.file", new { id = 1, drawerId = 4 }), ViaAssistant));
        Assert.Equal(0, app.Query(db => db.Bills.Include(b => b.Drawers).Single(b => b.Id == 1).Drawers.Count));
        var own = await app.Propose("bills.file", new { id = 1, drawerId = 4 }, Jordan);
        Assert.Equal("BillDrawer", own.Diff.Changes.Single().Entity);
        Assert.Equal(ChangeSetStatus.Applied, (await app.Vetoable.ApproveAsync(own.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task What_is_not_a_write_of_a_read_only_entity_is_an_assistants_suggestion_as_before(Provider p)
    {
        await using var app = Start(p);
        // Reading a read-only entity, and writing an ordinary one.
        var read = await app.Propose("memos.write_about_bill", new { id = 1, billId = 1 }, ViaAssistant, InitiatorKind.Agent);
        Assert.Equal("Memo", read.Diff.Changes.Single().Entity);
        Assert.Equal(ChangeSetStatus.Applied, (await app.Vetoable.ApproveAsync(read.Id, Priya)).Status);
        // A read-only FIELD of an ordinary entity is never a direct edit, but the app's own action may write it (ADR 0033 §4).
        var field = await app.Propose("tags.recode", new { id = 8, code = "LATE" }, ViaAssistant, InitiatorKind.Agent);
        Assert.Equal(ChangeSetStatus.Applied, (await app.Vetoable.ApproveAsync(field.Id, Priya)).Status);
        Assert.Equal("LATE", app.Query(db => db.Tags.Single(t => t.Id == 8).Code));
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task A_read_only_entity_the_assistant_may_not_know_of_is_refused_without_its_name(Provider p)
    {
        await using var app = Start(p);
        // Hidden and read-only: the sentence names the entity, so it is for people (the log); the assistant gets the generic words.
        var refused = await Assert.ThrowsAsync<VetoablePeopleOnlyException>(() => app.Propose("vaults.add", new { id = 1, amount = 5m }, ViaAssistant, InitiatorKind.Agent));
        Assert.Contains("An assistant may not change Vault", refused.Message);
        Assert.DoesNotContain("Vault", AgentView.SafeError(refused));
        Assert.Equal(1000m, app.Query(db => db.Vaults.Single().Total));
        var own = await app.Propose("vaults.add", new { id = 1, amount = 5m }, Jordan);
        Assert.Equal(ChangeSetStatus.Applied, (await app.Vetoable.ApproveAsync(own.Id, Priya)).Status);
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task The_assistants_tool_answers_with_the_refusal_and_makes_no_suggestion(Provider p)
    {
        await using var app = Start(dbs.Fresh(p), more: s => { s.AddLogging(); s.AddMcpServer().WithVetoableTools(o => o.AgentId = "agent:assistant"); });
        var tools = app.Services.GetRequiredService<VetoableToolset>().CreateTools(ViaAssistant);
        var answer = await tools.Single(t => t.Name == "bills_change").InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["id"] = 1, ["amount"] = 1m }));
        Assert.Contains("An assistant may not change Bill: it is read-only for assistants.", answer?.ToString());
        Assert.Empty(await app.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(default));
        Assert.Equal(100.4m, app.Query(db => db.Bills.Single(b => b.Id == 1).Amount));
        var made = await tools.Single(t => t.Name == "memos_write").InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["id"] = 1, ["text"] = "new" }));
        Assert.Contains("Pending", made?.ToString()); // the same tool path makes a suggestion where nothing is read-only
    }

    [Theory, MemberData(nameof(Databases.All), MemberType = typeof(Databases))]
    public async Task An_entity_declared_read_only_while_an_assistants_suggestion_waited_is_not_applied(Provider p)
    {
        var use = dbs.Fresh(p);
        await using var app = Start(use);
        var assistants = await app.Propose("memos.write", new { id = 1, text = "from the assistant" }, ViaAssistant, InitiatorKind.Agent);
        var persons = await app.Propose("memos.write", new { id = 1, text = "from a person" }, Jordan);

        // The app starts again with Memo declared read-only: what was suggested before is judged by what is declared now.
        await using var restarted = Start(use, MemoReadOnlyToo, create: false);
        var refused = await restarted.Vetoable.ApproveAsync(assistants.Id, Priya);
        Assert.Equal(ChangeSetStatus.Failed, refused.Status);
        Assert.Equal("An assistant may not change Memo: it is read-only for assistants. A person can ask for this change themselves. Nothing was applied.", refused.StatusReason);
        Assert.Equal("old", restarted.Query(db => db.Memos.Single().Text));
        Assert.Empty(AuditVerifier.Verify(refused, await restarted.Services.GetRequiredService<IChangeSetStore>().GetAuditAsync(refused.Id, default)).Problems);

        var applied = await restarted.Vetoable.ApproveAsync(persons.Id, Priya); // a person's own suggestion is not affected
        Assert.True(applied.Status == ChangeSetStatus.Applied, $"{applied.Status}: {applied.StatusReason}");
        Assert.Equal("from a person", restarted.Query(db => db.Memos.Single().Text));
    }
}
