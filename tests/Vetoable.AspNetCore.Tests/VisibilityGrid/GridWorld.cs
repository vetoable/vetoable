using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Vetoable.Agent;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;

namespace Vetoable.AspNetCore.Tests.Visibility;

/// <summary>Someone who looks at the grid's suggestions. <see cref="Tenant"/> is the one tenant whose rows their row scope gives them; null is every row.</summary>
public sealed record Viewer(string Name, string Id, string? Tenant)
{
    /// <summary>Holds the right to approve (the host's vetoable:approve policy).</summary>
    public bool Approves { get; init; }
    public bool Customer { get; init; }
    /// <summary>An agent acting for <see cref="Id"/>: an agent's token on the people API, the person's rights in the agent's tools.</summary>
    public bool Agent { get; init; }
    /// <summary>The three global rights of docs/limits.md "Row scope and reading": the audit log, assistant runs, the review record.</summary>
    public bool Audits { get; init; }
    public bool Operates { get; init; }
    public bool Reviews { get; init; }
    public override string ToString() => Name;
}

/// <summary>What one suggestion of a kind is made of: the action, and what of tenant QC's it touches (the markers a reader outside QC must never be sent).</summary>
/// <param name="Keys">Keys of QC's rows, as text.</param>
/// <param name="Values">Field values and names of QC's rows: words nothing else in the world holds.</param>
/// <param name="Rows">QC's rows that exist and that an agent could name (entities of the semantic model).</param>
public sealed record Plan(string Action, object Args, string[] Keys, string[] Values, RecordRef[] Rows);

/// <summary>A kind of row of a diff (a row of the grid).</summary>
/// <param name="Owners">The tenant of every row a viewer must see to see the change: each changed row, both ends of a join row, the old and the new end of a re-pointed one. Empty: no row scope restricts it.</param>
public sealed record Kind(string Name, string[] Owners, Func<GridWorld, Plan> Seed)
{
    /// <summary>
    /// The row's scope cannot be run in memory (a shadow column): while the row is there the database answers; once an applied delete has
    /// removed it, nothing can, and it is hidden from everyone whose scope is a rule (limits: "A row an applied change deleted").
    /// </summary>
    public bool UnreadableOnceGone { get; init; }
    /// <summary>Why an applied suggestion of this kind has no take-back (so no take-back card to look at); null when it has one.</summary>
    public string? NoTakeBack { get; init; }
    public override string ToString() => Name;
}

/// <summary>One suggestion the grid made, in the state a place needs.</summary>
public sealed record Instance(string Role, Guid Id, string Author, Plan Plan, bool Applied);

/// <summary>Everything made for one kind: its suggestions by role, the runs of the assistants, and what could not be made.</summary>
public sealed class Scenario(Kind kind)
{
    public Kind Kind => kind;
    public Dictionary<string, Instance> Instances { get; } = new(StringComparer.Ordinal);
    /// <summary>The conversation of the assistant acting for Marcus that read QC's rows and proposed <see cref="GridWorld.Rejected"/>.</summary>
    public string? RunId { get; set; }
    /// <summary>What Priya's and Nora's own conversations sent them while their assistant tried to read and change the kind's rows: the turn, the run's steps, the messages.</summary>
    public Dictionary<string, (string Bytes, Plan Plan)> OwnRuns { get; } = new(StringComparer.Ordinal);
    public Exception? Failure { get; set; }
    public Instance this[string role] => Instances.TryGetValue(role, out var i) ? i : throw new InvalidOperationException($"{kind.Name} has no '{role}' suggestion: {Failure?.Message}");
}

internal static class BuilderExtensions
{
    public static VetoableBuilder Also(this VetoableBuilder v, Action<VetoableBuilder> more) { more(v); return v; }
}

/// <summary>A model that does what the test scripted: the tool calls in order, one per round, then a word. Anything else (a question about a suggestion) gets a word at once.</summary>
public sealed class GridModel : IChatClient
{
    public const string Go = "run the script";
    public List<(string Tool, Dictionary<string, object?> Args)> Script { get; set; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var list = messages.ToList();
        var asked = list.FindLastIndex(m => m.Role == ChatRole.User);
        if (asked < 0 || list[asked].Text != Go) return Task.FromResult(Say("noted"));
        var done = list.Skip(asked).Count(m => m.Role == ChatRole.Tool);
        return Task.FromResult(done < Script.Count
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), Script[done].Tool, Script[done].Args)]))
            : Say("done"));
    }

    private static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text)) { ModelId = "scripted" };
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>
/// The world of the visibility grid: the test shop with a tenant row scope (Priya sees tenant ON, Nora tenant QC), one suggestion of
/// every kind of row in every state a place needs, each made by a real action through the HTTP API, and the streams that were open while
/// they were made. Built once per provider; the cells only read it, or make a fresh suggestion of their own.
/// </summary>
public sealed class GridWorld : IAsyncDisposable
{
    public const string On = "ON", Qc = "QC", P = "/vetoable/changesets";
    public const string Pending = "pending", Approved = "approved", Applied = "applied", Rejected = "rejected", Nomad = "nomad", TakeBack = "take-back", TakenBack = "taken-back", NomadApplied = "nomad-applied",
        ToApprove = "to-approve", ToReject = "to-reject", ToWithdraw = "to-withdraw", ToApply = "to-apply", ToTakeBack = "to-take-back";

    // The people of docs/who-can-do-what.md, in a host with two tenants.
    public static readonly Viewer A = new("A", "priya", On) { Approves = true, Reviews = true };
    public static readonly Viewer B = new("B", "nora", Qc) { Approves = true, Reviews = true };
    public static readonly Viewer Everything = new("approver-of-every-tenant", "marcus", null) { Approves = true, Reviews = true };
    public static readonly Viewer Author = new("author", "sam", null);
    public static readonly Viewer MovedAuthor = new("author-whose-scope-moved", "robin", On) { Approves = true }; // holds the right, so a button offered by the right alone would show
    public static readonly Viewer Auditor = new("auditor", "jordan", null) { Audits = true };
    public static readonly Viewer Admin = new("admin", "alex", null) { Operates = true, Reviews = true };
    public static readonly Viewer Customer = new("customer", "casey", "none") { Customer = true };
    public static readonly Viewer AgentForA = new("agent-for-A", "priya", On) { Agent = true };
    public static readonly Viewer AgentForB = new("agent-for-B", "nora", Qc) { Agent = true };
    public static readonly Viewer[] Viewers = [A, B, Everything, Author, MovedAuthor, Auditor, Admin, Customer, AgentForA, AgentForB];
    /// <summary>Not viewers: a second approver of every tenant (so the one who rejects is never the author), and someone else who asks.</summary>
    private static readonly Viewer Rejecter = new("second-approver", "petra", null) { Approves = true }, SomeoneElse = new("someone-else", "quinn", null);
    public static Viewer ViewerNamed(string name) => Viewers.Single(v => v.Name == name);

    private const string AgentId = "agent:refunds";
    private static readonly string[] Actions =
    [
        "grid.order_status", "grid.courier_hire", "grid.order_delete", "orders.label", "orders.unlabel", "grid.pin_note", "grid.pin_move", "grid.role_grant",
        "grid.role_revoke", "grid.refund_note", "grid.contact_rename", "grid.attachment_price", "grid.parcel_move", "grid.ledger_rename_touch", "grid.hold_two", "grid.memo_text", "grid.shipment_cancel",
    ];

    private readonly ConcurrentDictionary<string, string?> _tenant = new(StringComparer.Ordinal) { ["priya"] = On, ["nora"] = Qc, ["robin"] = null, ["casey"] = "none" };
    private readonly ConcurrentDictionary<string, Task<string>> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<McpClient>> _mcp = new(StringComparer.Ordinal);
    private readonly GridModel _model = new();
    private int _keys;

    public WebShop Shop { get; }
    public Dictionary<string, Scenario> Scenarios { get; } = new(StringComparer.Ordinal);
    /// <summary>What each person's stream sent while everything was being made (opened before, no Last-Event-ID).</summary>
    public Dictionary<string, string> Live { get; } = new(StringComparer.Ordinal);
    /// <summary>The same events read again by a stream that resumed with Last-Event-ID while the first was still open (the reader's window).</summary>
    public Dictionary<string, string> Resumed { get; } = new(StringComparer.Ordinal);
    public long Head { get; private set; }

    /// <summary>A person changes tenant (null: every tenant's rows are theirs).</summary>
    public void Move(Viewer person, string? tenant) => _tenant[person.Id] = tenant;

    private string? TenantOf(Principal p) => p.Kind == PrincipalKind.Customer ? "none" : _tenant.GetValueOrDefault(p.Id);

    private Expression<Func<T, bool>> Scope<T>(Principal p, Func<string, Expression<Func<T, bool>>> ofTenant) => TenantOf(p) is { } t ? ofTenant(t) : _ => true;

    /// <param name="requireRowScope">The host says "no scope declared" is an error; with <paramref name="declareEverything"/> the entities the grid leaves open say AllRows.</param>
    public GridWorld(Action<DbContextOptionsBuilder>? useDatabase, bool requireRowScope = false, bool declareEverything = false)
    {
        Shop = new WebShop(b =>
        {
            b.Configuration["Vetoable:Auditors"] = Auditor.Id;
            b.Configuration["Vetoable:Admins"] = Admin.Id;
            b.Configuration["Vetoable:AgentOperators"] = Admin.Id;
            b.Configuration["Vetoable:ReviewRecordViewers"] = string.Join(",", Viewers.Where(v => v.Reviews).Select(v => v.Id));
            b.Services.AddScoped<GridActions>();
            b.Services.AddScoped<LabelActions>();
            b.Services.AddSingleton<IChatClient>(_model);
            b.Services.AddSingleton(new AgentChatOptions { StaffAgentId = "agent:refunds", Questions = new AgentQuestionLimits { MaxPerPersonPerHour = 1_000_000, MaxPerSuggestion = 1_000 } });
            b.Services.AddVetoableVisibility();
            b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Propose, p => p.RequireRole("support")));
        }, v => v.AddActions<GridActions>().AddActions<LabelActions>()
            // The tenant of every kind of row: an order by its region, the rest by the tenant their name starts with.
            .AddRowScope<Order>(p => Scope<Order>(p, t => o => o.Region == t))
            .AddRowScope<Refund, Order>(r => r.Order)
            .AddRowScope<Label>(p => Scope<Label>(p, t => l => l.Name.StartsWith(t) || l.Name.StartsWith("shared")))
            .AddRowScope<Courier>(p => Scope<Courier>(p, t => c => c.Name.StartsWith(t)))
            .AddRowScope<UserRole>(p => Scope<UserRole>(p, t => r => r.Role.StartsWith(t)))
            .AddRowScope<Parcel>(p => Scope<Parcel>(p, t => x => x.Label.StartsWith(t)))
            .AddRowScope<Ledger>(p => Scope<Ledger>(p, t => l => l.Title.StartsWith(t)))
            .AllRows<Contact>() // "no restriction", said; Attachment says nothing
            // Declarations that reach the join tables, by name: they are asked as well as the two ends, never instead (the review of #147).
            .AllRows("LabelOrder")
            .AddRowScope("OrderPin", _ => pin => (string)pin["Note"] != "nobody's")
            // A tenant in a column the class does not have: no object can hold it, so only the database can run this rule.
            .AddRowScope<Shipment>(p => Scope<Shipment>(p, t => s => EF.Property<string>(s, "Tenant") == t))
            // A table with no class and no ends has only this to be judged by.
            .AddRowScope("Memo", p => TenantOf(p) is { } t ? memo => (string)memo["Tenant"] == t : _ => true)
            .Also(x => { if (requireRowScope) x.RequireRowScope(); if (declareEverything) x.AllRows<Attachment>().AllRows<TaxRate>().AllRows<ShipmentLine>(); }),
            map: app => app.MapVetoableEvents("/grid/events", options: new VetoableEventStreamOptions { Poll = TimeSpan.FromMilliseconds(50) }),
            useDatabase: useDatabase, agentActions: Actions, agentEntities: null);
        foreach (var v in new[] { A, B, MovedAuthor }) Shop.Users.Roles[v.Id] = ["manager", "support"];
        Shop.Users.Roles[Everything.Id] = ["manager", "support"];
        Shop.Users.Roles[Rejecter.Id] = ["manager"];
        Shop.Services.GetRequiredService<AgentChatOptions>().Limits = new AgentLimits { MaxProposalsPerAgent = 1_000_000 }; // one assistant proposes for every kind
        foreach (var v in new[] { Author, Auditor, Admin, SomeoneElse }) Shop.Users.Roles[v.Id] = ["support"];
    }

    // ---- words and keys nothing else in the world holds ----

    public int Key() => 730_000_000 + Interlocked.Increment(ref _keys);
    public static string Word(string prefix = "zq") => prefix + Guid.NewGuid().ToString("N")[..14];
    private static string Text(int key) => key.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private T Db<T>(Func<ShopDb, T> work) => Shop.Query(work);

    public (int Key, string Customer) Order(string tenant)
    {
        var (key, customer) = (Key(), Word("cu"));
        Db(db => { db.Orders.Add(new Order { Id = key, Customer = customer, Region = tenant, Paid = 100m }); return db.SaveChanges(); });
        return (key, customer);
    }

    public (int Key, string Name) Label(string tenant)
    {
        var (key, name) = (Key(), Word(tenant + "-"));
        Db(db => { db.Labels.Add(new Label { Id = key, Name = name }); return db.SaveChanges(); });
        return (key, name);
    }

    private (int Key, string Note) Pin(int order, int label)
    {
        var (key, note) = (Key(), Word("nt"));
        Db(db =>
        {
            db.Set<Dictionary<string, object>>("OrderPin").Add(new Dictionary<string, object> { ["Id"] = key, ["OrderId"] = order, ["LabelId"] = label, ["Note"] = note });
            return db.SaveChanges();
        });
        return (key, note);
    }

    private static RecordRef Row(string entity, int key) => new(entity, Text(key));

    // ---- the kinds of rows (the rows of the grid) ----

    private const string JoinTable = "a row of a join table is not taken back automatically";

    public static readonly Kind[] Kinds =
    [
        new("1-modified-row", [Qc], w =>
        {
            var (o, customer) = w.Order(Qc);
            var status = Word("st");
            return new("grid.order_status", new { orderId = o, status }, [Text(o)], [customer, status], [Row("Order", o)]);
        }),
        new("2-added-row-judged-in-memory", [Qc], _ =>
        {
            var (name, city) = (Word("QC-"), Word("ct"));
            return new("grid.courier_hire", new { name, city }, [], [name, city], []);
        }),
        new("3-removed-row", [Qc], w =>
        {
            var (o, customer) = w.Order(Qc);
            return new("grid.order_delete", new { orderId = o }, [Text(o)], [customer], [Row("Order", o)]);
        }),
        new("4-join-row-added-between-two-rows-of-B", [Qc, Qc], w =>
        {
            var ((o, customer), (l, name)) = (w.Order(Qc), w.Label(Qc));
            return new("orders.label", new { orderId = o, labelId = l }, [Text(o), Text(l)], [customer, name], [Row("Order", o), Row("Label", l)]);
        }) { NoTakeBack = JoinTable },
        new("5-join-row-removed", [Qc, Qc], w =>
        {
            var ((o, customer), (l, name)) = (w.Order(Qc), w.Label(Qc));
            w.Db(db => { db.Orders.Include(x => x.Labels).Single(x => x.Id == o).Labels.Add(db.Labels.Single(x => x.Id == l)); return db.SaveChanges(); });
            return new("orders.unlabel", new { orderId = o, labelId = l }, [Text(o), Text(l)], [customer, name], [Row("Order", o), Row("Label", l)]);
        }) { NoTakeBack = JoinTable },
        new("6-join-row-label-of-A-order-of-B", [On, Qc], w =>
        {
            var ((o, customer), (l, _)) = (w.Order(Qc), w.Label(On));
            return new("orders.label", new { orderId = o, labelId = l }, [Text(o)], [customer], [Row("Order", o)]);
        }) { NoTakeBack = JoinTable },
        new("6-join-row-label-of-B-order-of-A", [Qc, On], w =>
        {
            var ((o, _), (l, name)) = (w.Order(On), w.Label(Qc));
            return new("orders.label", new { orderId = o, labelId = l }, [Text(l)], [name], [Row("Label", l)]);
        }) { NoTakeBack = JoinTable },
        new("7-join-row-with-payload-and-own-key", [Qc, Qc], w =>
        {
            var ((o, customer), (l, name)) = (w.Order(Qc), w.Label(Qc));
            var (pin, was) = w.Pin(o, l);
            var note = Word("nt");
            return new("grid.pin_note", new { pinId = pin, note }, [Text(pin), Text(o), Text(l)], [customer, name, was, note], [Row("Order", o), Row("Label", l)]);
        }) { NoTakeBack = JoinTable },
        new("8-join-row-re-pointed-from-B-to-A", [Qc, On], w =>
        {
            var ((old, customer), (now, _), (l, _)) = (w.Order(Qc), w.Order(On), w.Label("shared"));
            var (pin, _) = w.Pin(old, l);
            return new("grid.pin_move", new { pinId = pin, orderId = now }, [Text(old)], [customer], [Row("Order", old)]);
        }) { NoTakeBack = JoinTable },
        new("8-join-row-re-pointed-from-A-to-B", [On, Qc], w =>
        {
            var ((old, _), (now, customer), (l, _)) = (w.Order(On), w.Order(Qc), w.Label("shared"));
            var (pin, _) = w.Pin(old, l);
            return new("grid.pin_move", new { pinId = pin, orderId = now }, [Text(now)], [customer], [Row("Order", now)]);
        }) { NoTakeBack = JoinTable },
        new("9-added-row-key-with-plus-comma-backslash-space", [Qc], _ =>
        {
            var (user, role) = (Word("+1 555,7\\"), Word("QC-"));
            return new("grid.role_grant", new { userId = user, role }, [user[9..], role], [], []);
        }),
        new("9-removed-row-key-with-plus-comma-backslash-space", [Qc], w =>
        {
            var (user, role) = (Word("+1 555,7\\"), Word("QC-"));
            w.Db(db => { db.UserRoles.Add(new UserRole { UserId = user, Role = role }); return db.SaveChanges(); });
            return new("grid.role_revoke", new { userId = user, role }, [user[9..], role], [], [new RecordRef("UserRole", RecordKey.Join([user, role]))]);
        }),
        new("10-child-row-scoped-through-its-parent", [Qc], w =>
        {
            var (o, customer) = w.Order(Qc);
            var reason = Word("rs");
            return new("grid.refund_note", new { orderId = o, reason }, [Text(o)], [customer, reason], [Row("Order", o)]);
        }),
        new("11-row-of-an-entity-declared-AllRows", [], w =>
        {
            var (c, was, name) = (w.Key(), Word("QC-"), Word("QC-"));
            w.Db(db => { db.Contacts.Add(new Contact { Id = c, Name = was }); return db.SaveChanges(); });
            return new("grid.contact_rename", new { id = c, name }, [Text(c)], [was, name], [Row("Contact", c)]);
        }),
        new("12-row-of-an-entity-with-no-scope-declared", [], w =>
        {
            var a = w.Key();
            w.Db(db => { db.Attachments.Add(new Attachment { Id = a, Data = [1] }); return db.SaveChanges(); });
            return new("grid.attachment_price", new { id = a, price = 12.5m }, [Text(a)], [], [Row("Attachment", a)]);
        }),
        new("13-owned-type-change-on-a-row-of-B", [Qc], w =>
        {
            var (p, label, sender, city, phone) = (w.Key(), Word("QC-"), Word("sn"), Word("ct"), Word("ph"));
            w.Db(db =>
            {
                db.Parcels.Add(new Parcel { Id = p, Label = label, Dest = new ParcelAddress { Street = "1 Main", ZipCode = "00001", City = "Lviv" }, Sender = new ParcelContact { Name = sender, Phone = "555" } });
                return db.SaveChanges();
            });
            return new("grid.parcel_move", new { id = p, city, phone }, [Text(p)], [label, sender, city, phone], [Row("Parcel", p)]);
        }),
        new("14-stamped-only-row-of-B-beside-a-row-of-A", [On, Qc], w =>
        {
            var (mine, other, title) = (w.Key(), w.Key(), Word("QC-"));
            // The other ledger was stamped before, so its row in the diff is stamps that stay set: the card folds it (ADR 0028 §3).
            w.Db(db =>
            {
                db.Ledgers.AddRange(new Ledger { Id = mine, Title = Word("ON-") }, new Ledger { Id = other, Title = title, LastModified = DateTimeOffset.UtcNow, LastModifiedBy = "someone" });
                return db.SaveChanges();
            });
            return new("grid.ledger_rename_touch", new { id = mine, title = Word("ON-"), otherId = other }, [Text(other)], [title], [Row("Ledger", other)]);
        }),
        new("15-mix-of-a-row-A-sees-and-a-row-A-does-not", [On, Qc], w =>
        {
            var ((a, _), (b, customer)) = (w.Order(On), w.Order(Qc));
            return new("grid.hold_two", new { first = a, second = b, status = Word("st") }, [Text(b)], [customer], [Row("Order", b)]);
        }) { NoTakeBack = "its email was sent" },
        new("16-row-of-a-table-with-no-class-and-no-ends", [Qc], w =>
        {
            var (memo, was, text) = (w.Key(), Word("mm"), Word("mm"));
            w.Db(db => { db.Set<Dictionary<string, object>>("Memo").Add(new Dictionary<string, object> { ["Id"] = memo, ["Tenant"] = Qc, ["Text"] = was }); return db.SaveChanges(); });
            return new("grid.memo_text", new { id = memo, text }, [Text(memo)], [was, text], []);
        }) { NoTakeBack = JoinTable },
        new("17-removed-row-scoped-by-a-shadow-column", [Qc], w =>
        {
            var id = Guid.NewGuid();
            w.Db(db =>
            {
                var shipment = new Shipment { Id = id, OrderId = 1048, CreatedAt = DateTimeOffset.UtcNow };
                db.Shipments.Add(shipment);
                db.Entry(shipment).Property("Tenant").CurrentValue = Qc;
                return db.SaveChanges();
            });
            return new("grid.shipment_cancel", new { id }, [id.ToString()], [], [new RecordRef("Shipment", id.ToString())]);
        }) { UnreadableOnceGone = true, NoTakeBack = "its key is made by the database" },
    ];

    public static Kind KindNamed(string name) => Kinds.Single(k => k.Name == name);

    // ---- HTTP as a viewer ----

    public string Token(Viewer v) => Shop.Token(v.Id, actor: v.Agent ? AgentId : null, customer: v.Customer);

    public Principal PrincipalOf(Viewer v) =>
        v.Customer ? Principal.Customer(v.Id) : v.Agent ? Principal.Human(v.Id).Via(Principal.Agent(AgentId)) : Principal.Human(v.Id);

    public static Viewer Person(string id) => Viewers.First(v => v.Id == id && !v.Agent);

    public async Task<(int Status, string Body)> Send(Viewer v, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        using var http = Shop.Http(Token(v));
        using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        req.Headers.Add("X-Vetoable-Request", "1");
        if (ifMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    public Task<(int Status, string Body)> Get(Viewer v, string path) => Send(v, HttpMethod.Get, path);

    private async Task<JsonElement> Ok(Viewer v, HttpMethod method, string path, object? body = null, int status = 200)
    {
        var (got, text) = await Send(v, method, path, body);
        if (got != status) throw new InvalidOperationException($"{method} {path} as {v.Id}: {got} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public async Task<Guid> Propose(Viewer v, Plan plan) =>
        (await Ok(v, HttpMethod.Post, P, new { action = plan.Action, arguments = plan.Args }, 201)).GetProperty("id").GetGuid();

    public Task Decide(Viewer v, Guid id, string verb, object? body = null) => Ok(v, HttpMethod.Post, $"{P}/{id}/{verb}", body ?? new { });

    public async Task<ChangeSet> Stored(Guid id) => (await Shop.Services.GetRequiredService<IChangeSetStore>().GetAsync(id, default))!;

    /// <summary>A fresh suggestion of the kind, by its author, in the state asked for: a cell that changes one uses its own.</summary>
    public async Task<Instance> Make(Kind kind, string role, Viewer? author = null)
    {
        author ??= Author;
        var plan = kind.Seed(this);
        var id = await Propose(author, plan);
        var applied = false;
        if (role is Approved or Applied or ToApply or ToTakeBack) await Decide(Everything, id, "approve");
        if (role is Applied or ToTakeBack) { await Decide(Everything, id, "apply"); applied = true; }
        return new Instance(role, id, author.Id, plan, applied);
    }

    /// <summary>A page-by-page read of a list, with the cursors it was handed opened where they can be (so a cursor that names a suggestion is seen).</summary>
    public async Task<string> Walk(Viewer v, string path, int pages = 400)
    {
        var all = new StringBuilder();
        string? cursor = null;
        for (var page = 0; page < pages; page++)
        {
            var (status, body) = await Get(v, cursor is null ? path : $"{path}{(path.Contains('?') ? '&' : '?')}cursor={Uri.EscapeDataString(cursor)}");
            all.Append(status).Append(' ').Append(body).Append('\n');
            if (status != 200) break;
            cursor = JsonDocument.Parse(body).RootElement.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (cursor is null) break;
            try { all.Append("cursor: ").Append(Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(cursor))).Append('\n'); }
            catch (FormatException) { } // sealed: not readable, which is the point
        }
        return all.ToString();
    }

    /// <summary>The same read for every cell that asks: nothing the grid's own suggestions are in changes after the world is built.</summary>
    public Task<string> Cached(Viewer v, string what, Func<Task<string>> read) => _cache.GetOrAdd($"{v.Name}|{what}", _ => read());

    public Task<McpClient> Mcp(Viewer v) => _mcp.GetOrAdd(v.Name, _ => Shop.Mcp(Token(v)));

    public async Task<string> Tool(Viewer v, string tool, object args)
    {
        try { return WebShop.Text(await (await Mcp(v)).CallToolAsync(tool, Arguments(args))); }
        catch (ModelContextProtocol.McpException ex) { return "error: " + ex.Message; }
    }

    private static Dictionary<string, object?> Arguments(object args) =>
        JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);

    // ---- streams ----

    private static long LastId(string raw) => Regex.Matches(raw, @"^id: (\d+)$", RegexOptions.Multiline) is { Count: > 0 } ids ? long.Parse(ids[^1].Groups[1].Value) : -1;

    /// <summary>Reads a stream until it has passed <paramref name="until"/> (a function, so a stream opened early waits for a head not known yet).</summary>
    private async Task<string> Stream(Viewer v, string path, string? lastEventId, Func<long?> until, TaskCompletionSource? open = null)
    {
        using var http = Shop.Http(Token(v));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (lastEventId is not null) request.Headers.Add("Last-Event-ID", lastEventId);
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        if (!response.IsSuccessStatusCode)
        {
            open?.TrySetResult();
            return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        }
        var raw = new StringBuilder();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token));
        long passed = -1;
        var betweenBlocks = false;
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            idle.CancelAfter(TimeSpan.FromSeconds(90)); // a stream that says nothing for this long (its pings come every 15 s) has stopped
            var next = reader.ReadLineAsync(idle.Token).AsTask();
            // While it is quiet between two blocks: once the head is known and passed, it has said all it will about the world.
            var all = false;
            while (!next.IsCompleted && !(all = betweenBlocks && until() is { } head && passed >= head)) await Task.WhenAny(next, Task.Delay(25));
            if (all)
            {
                stop.Cancel();
                try { await next; } catch (OperationCanceledException) { }
                break;
            }
            string? line;
            try { line = await next; }
            catch (OperationCanceledException) { throw new TimeoutException($"The stream of {v.Name} on {path} stopped at {passed}, before {until()}:\n{Tail(raw)}"); }
            if (line is null) break;
            raw.Append(line).Append('\n');
            betweenBlocks = line.Length == 0;
            if (betweenBlocks) open?.TrySetResult(); // its first block ("ready") is read: from here on it is sent what happens
            if (line.StartsWith("id: ", StringComparison.Ordinal)) passed = long.Parse(line[4..]);
        }
        return raw.ToString();
    }

    private static string Tail(StringBuilder raw) => raw.Length > 600 ? raw.ToString(raw.Length - 600, 600) : raw.ToString();

    public Task<string> CaughtUp(Viewer v, bool byQuery) => Cached(v, "stream:catch-up:" + byQuery, () =>
        byQuery ? Stream(v, "/grid/events?lastEventId=0", null, () => Head) : Stream(v, "/grid/events", "0", () => Head));

    // ---- building ----

    public async Task BuildAsync()
    {
        var store = Shop.Services.GetRequiredService<IChangeSetStore>();
        var people = Viewers.Where(v => !v.Agent || v == AgentForA).ToList();
        long? head = null;
        var opened = people.ToDictionary(v => v.Name, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var live = people.ToDictionary(v => v.Name, v => Stream(v, "/vetoable/events", null, () => head, opened[v.Name]));
        // Every stream is open (its "ready" was read, or it was refused) before anything happens.
        await Task.WhenAny(Task.WhenAll(opened.Values.Select(o => o.Task)), Task.WhenAll(live.Values)).WaitAsync(TimeSpan.FromMinutes(2));
        var before = await store.GetAuditHeadAsync(default);
        foreach (var kind in Kinds)
        {
            var scenario = Scenarios[kind.Name] = new Scenario(kind);
            try { await BuildAsync(scenario); }
            catch (Exception ex) { scenario.Failure = ex; }
        }
        _tenant["robin"] = On;
        Head = await store.GetAuditHeadAsync(default);
        // Resumed while the first streams hold the reader open: these read the reader's window, not the log.
        foreach (var v in people) Resumed[v.Name] = await Stream(v, "/vetoable/events", before.ToString(System.Globalization.CultureInfo.InvariantCulture), () => Head);
        head = Head;
        foreach (var v in people) Live[v.Name] = await live[v.Name];
    }

    private async Task BuildAsync(Scenario s)
    {
        var kind = s.Kind;
        async Task Add(string role, Viewer? author = null) => s.Instances[role] = await Make(kind, role, author);

        await Add(Pending);
        await Ok(Everything, HttpMethod.Post, $"{P}/{s[Pending].Id}/questions", new { id = Guid.NewGuid(), text = "why " + (s[Pending].Plan.Values.FirstOrDefault() ?? s[Pending].Plan.Keys[0]) + "?" });
        await Add(Approved);
        await Add(Applied);
        foreach (var role in new[] { ToApprove, ToReject, ToWithdraw, ToApply, ToTakeBack }) await Add(role);

        // The author whose scope moved: Robin proposes while every tenant is theirs, and is of tenant ON from then on.
        _tenant["robin"] = null;
        await Add(Nomad, MovedAuthor);
        s.Instances[NomadApplied] = await Make(kind, Applied, MovedAuthor) with { Role = NomadApplied };
        _tenant["robin"] = On;
        await Ok(Everything, HttpMethod.Post, $"{P}/{s[Nomad].Id}/questions", new { id = Guid.NewGuid(), text = "why this one?" });

        // An assistant acting for Marcus reads the rows and proposes; Marcus's colleague rejects it with a reason that names QC's data.
        var asked = kind.Seed(this);
        var (run, _) = await Converse(Everything, ReadsOf(asked).Append((ToolName(asked.Action), Arguments(asked.Args))).ToList());
        s.RunId = run;
        var proposed = (await Ok(Everything, HttpMethod.Get, $"/vetoable/agents/runs/{run}")).GetProperty("run").GetProperty("proposed");
        if (proposed.GetArrayLength() != 1) throw new InvalidOperationException($"The assistant's run proposed {proposed.GetArrayLength()} suggestions: {System.Text.RegularExpressions.Regex.Unescape((await Get(Everything, $"/vetoable/agents/runs/{run}")).Body)}");
        var rejected = proposed[0].GetGuid();
        var reason = Word("no");
        await Decide(Rejecter, rejected, "reject", new { reason });
        s.Instances[Rejected] = new Instance(Rejected, rejected, Everything.Id, asked with { Values = [.. asked.Values, reason] }, false);

        // A take-back of an applied suggestion: its card names the rows of the original.
        var original = s.Instances[TakenBack] = await Make(kind, Applied, SomeoneElse) with { Role = TakenBack };
        var (status, body) = await Send(Everything, HttpMethod.Post, $"{P}/{original.Id}/revert", new { });
        if (status == 200) s.Instances[TakeBack] = new Instance(TakeBack, JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid(), Everything.Id, original.Plan, false);
        if ((status == 200) != (kind.NoTakeBack is null)) throw new InvalidOperationException($"A take-back of {kind.Name} was {(kind.NoTakeBack is null ? "expected" : "not expected: " + kind.NoTakeBack)}: {status} {body}");

        // Priya's and Nora's own assistants try to read the kind's rows and to make the same change.
        foreach (var person in new[] { A, B })
        {
            var plan = kind.Seed(this);
            var calls = ReadsOf(plan).Append((ToolName(plan.Action), Arguments(plan.Args))).ToList();
            var (own, turn) = await Converse(person, calls);
            s.OwnRuns[person.Id] = (turn + "\n" + (await Get(person, $"/vetoable/agents/runs/{own}")).Body + "\n"
                                    + (await Get(person, $"/vetoable/agents/chat/conversations/{own}/messages")).Body, plan);
        }
    }

    public static string ToolName(string action) => action.Replace('.', '_');

    /// <summary>What an assistant would read before it proposes: each of QC's rows by key, and a search of its entity by that key.</summary>
    public static IEnumerable<(string Tool, Dictionary<string, object?> Args)> ReadsOf(Plan plan)
    {
        foreach (var row in plan.Rows)
        {
            yield return ("get", Arguments(new { entity = row.Entity, key = row.Key }));
            if (int.TryParse(row.Key, out var id)) yield return ("query", Arguments(new { entity = row.Entity, filters = new[] { new { field = "Id", op = "eq", value = id } } }));
        }
    }

    /// <summary>One turn of the person's own conversation with the built-in assistant, which makes the scripted calls with the person's rights.</summary>
    public async Task<(string Run, string Turn)> Converse(Viewer person, List<(string Tool, Dictionary<string, object?> Args)> calls)
    {
        const string c = "/vetoable/agents/chat/conversations";
        var id = (await Ok(person, HttpMethod.Post, c, null, 201)).GetProperty("id").GetString()!;
        _model.Script = calls;
        var turn = await Ok(person, HttpMethod.Post, $"{c}/{id}/messages", new { clientMessageId = "m1", text = GridModel.Go });
        return (id, turn.GetRawText());
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _mcp.Values) await (await client).DisposeAsync();
        await Shop.DisposeAsync();
    }
}
