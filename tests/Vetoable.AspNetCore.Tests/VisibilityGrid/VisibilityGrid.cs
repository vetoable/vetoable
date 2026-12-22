using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vetoable.EntityFrameworkCore;
using Vetoable.EntityFrameworkCore.Tests;
using static Vetoable.AspNetCore.Tests.Visibility.GridWorld;

namespace Vetoable.AspNetCore.Tests.Visibility;

/// <summary>What a viewer is to be given of one suggestion.</summary>
public enum Sight
{
    /// <summary>The same answer as for a suggestion that does not exist: status and body; in no list, count, cursor, stream or export; no action succeeds.</summary>
    Hidden,
    /// <summary>The suggestion with its rows.</summary>
    Full,
    /// <summary>Their own suggestion, without the rows (keys, values, names) their row scope no longer gives them.</summary>
    OwnWithoutRows,
}

/// <summary>The world of one test class, built on its first cell.</summary>
public sealed class GridHost : IAsyncLifetime
{
    private Task<GridWorld>? _world;
    private GridWorld? _made;

    public Task<GridWorld> World(Action<DbContextOptionsBuilder>? database) => _world ??= Build(database);

    private async Task<GridWorld> Build(Action<DbContextOptionsBuilder>? database)
    {
        _made = new GridWorld(database);
        await _made.BuildAsync();
        return _made;
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() { if (_made is not null) await _made.DisposeAsync(); }
}

/// <summary>
/// The visibility grid (ADR 0006 and its amendments, docs/who-can-do-what.md "Who sees what", docs/limits.md "Row scope and reading"):
/// one theory over every kind of row a suggestion's diff can hold × every place a person or an assistant can learn of the suggestion or
/// act on it × every kind of viewer. The expectation is written once, in <see cref="Rule"/>; a cell that fails names the row kind, the
/// place and the viewer. Everything goes through the HTTP endpoints, the MCP endpoint and the service of a real host.
/// </summary>
public abstract class VisibilityGrid(GridHost host)
{
    /// <summary>The provider's fresh database; null is the host's own in-memory SQLite.</summary>
    protected abstract Action<DbContextOptionsBuilder>? Database { get; }

    /// <summary>
    /// THE RULE, once. A person sees a suggestion if they asked for it, or may approve it AND their row scope holds every row it
    /// changes, deletes or creates (for a join row: both ends; for a re-pointed one: the old end and the new). Anyone else is to be
    /// answered as if it did not exist. The one who asked keeps it, without the rows they no longer see.
    /// </summary>
    public static Sight Rule(Viewer viewer, Kind kind, Instance suggestion)
    {
        if (viewer.Customer || viewer.Agent) return Sight.Hidden; // who-can-do-what "Who is staff": the people API is for staff persons; an agent's token is not a person's
        // Every row: of a take-back, the rows of the suggestion it takes back count too - they are the same tenants' rows.
        // A row an applied delete removed is still judged, by what it was.
        var everyRow = viewer.Tenant is null || kind.Owners.All(tenant => tenant == viewer.Tenant);
        if (kind.UnreadableOnceGone && suggestion.Applied && viewer.Tenant is not null) everyRow = false; // gone, and its scope cannot be run on what is left
        if (viewer.Id == suggestion.Author) return everyRow ? Sight.Full : Sight.OwnWithoutRows;
        return viewer.Approves && everyRow ? Sight.Full : Sight.Hidden;
    }

    /// <summary>The same rule for an assistant's tools: it reads and changes a row only if the person it acts for could (ADR 0006 §2).</summary>
    public static bool AssistantMay(Viewer viewer, Kind kind) => kind.Owners.All(tenant => tenant == viewer.Tenant);

    public static IEnumerable<object[]> Cells() =>
        from kind in Kinds from place in Places.All from viewer in Viewers
        where place.Applies(viewer, kind)
        select new object[] { kind.Name, place.Name, viewer.Name };

    [Theory]
    [MemberData(nameof(Cells), MemberType = typeof(VisibilityGrid))]
    public async Task Cell(string row, string place, string viewer)
    {
        var world = await host.World(Database);
        var scenario = world.Scenarios[row];
        if (scenario.Failure is not null) throw new InvalidOperationException($"The suggestions of '{row}' could not be made: {scenario.Failure.Message}", scenario.Failure);
        var at = Places.All.Single(p => p.Name == place);
        await at.Check(new Probe(world, scenario, ViewerNamed(viewer)));
    }

    /// <summary>Row kind 12 under RequireRowScope: an entity with no scope cannot exist (startup names it), and what cannot declare one - a join table - is still judged by its ends.</summary>
    [Fact]
    public async Task With_RequireRowScope_an_entity_without_a_scope_stops_startup_and_a_join_table_is_still_judged_by_its_ends()
    {
        var refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var undeclared = new GridWorld(Database, requireRowScope: true, declareEverything: false);
            undeclared.Shop.Services.GetRequiredService<SemanticModel>();
        });
        Assert.Contains("Row scope is required but not declared for:", refused.ToString());
        Assert.Contains("Attachment", refused.ToString());

        await using var world = new GridWorld(Database, requireRowScope: true, declareEverything: true);
        var kind = KindNamed("4-join-row-added-between-two-rows-of-B");
        var hidden = await world.Make(kind, Pending);
        Assert.Equal(404, (await world.Get(A, $"{P}/{hidden.Id}")).Status);
        Assert.Equal(200, (await world.Get(B, $"{P}/{hidden.Id}")).Status);
    }
}

/// <summary>One cell at work: a viewer at a place, looking for the suggestions of one row kind.</summary>
public sealed class Probe(GridWorld world, Scenario scenario, Viewer viewer)
{
    public GridWorld World => world;
    public Scenario Scenario => scenario;
    public Viewer Viewer => viewer;
    public Kind Kind => scenario.Kind;

    public Sight See(Instance i) => VisibilityGrid.Rule(viewer, scenario.Kind, i);

    /// <summary>The waiting suggestion a place looks at: for the author whose scope moved, their own.</summary>
    public Instance The(string role) => role == Pending && viewer == MovedAuthor ? scenario[Nomad] : scenario[role];

    private static readonly Regex Trace = new("\"traceId\":\"[^\"]*\"", RegexOptions.Compiled);

    /// <summary>An answer without what differs between any two requests: the trace id, and the id or key that was asked for.</summary>
    public static string Same((int Status, string Body) answer, string asked) =>
        $"{answer.Status} {Trace.Replace(answer.Body, "").Replace(asked.Length >= 8 ? asked : $"\"{asked}\"", "<asked>")}";

    public static bool Holds(string bytes, Guid id) =>
        bytes.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase) || bytes.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase);

    private static string Where(string bytes, string marker)
    {
        var at = bytes.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? "" : bytes[Math.Max(0, at - 200)..Math.Min(bytes.Length, at + marker.Length + 200)];
    }

    /// <summary>None of QC's keys, values or names of this suggestion's rows, nor (with <paramref name="id"/>) the suggestion's id, anywhere in what was sent.</summary>
    public void NoLeak(string bytes, Instance i, bool id, bool keys = true)
    {
        if (id && Holds(bytes, i.Id))
            Assert.Fail($"{viewer} was sent the id of the '{i.Role}' suggestion {i.Id}: …{Where(bytes, i.Id.ToString("D")) + Where(bytes, i.Id.ToString("N"))}…");
        foreach (var marker in (keys ? i.Plan.Keys : []).Concat(i.Plan.Values))
            if (bytes.Contains(marker, StringComparison.Ordinal))
                Assert.Fail($"{viewer} was sent '{marker}' of a row outside their scope ('{i.Role}' suggestion {i.Id}): …{Where(bytes, marker)}…");
    }

    /// <summary>A place that answers about one suggestion by its id: hidden means the very answer a made-up id gets.</summary>
    public async Task ById(string role, Func<string, Task<(int Status, string Body)>> ask, Sight? sight = null, Func<(int Status, string Body), bool>? found = null)
    {
        var i = The(role);
        await ById(i.Id.ToString("D"), Guid.NewGuid().ToString("D"), ask, sight ?? See(i), i, found ?? (a => a.Status == 200 && Holds(a.Body, i.Id)));
    }

    public async Task ById(string real, string madeUp, Func<string, Task<(int Status, string Body)>> ask, Sight sight, Instance i, Func<(int Status, string Body), bool> found)
    {
        var (answer, missing) = (await ask(real), await ask(madeUp));
        if (sight == Sight.Hidden)
        {
            Assert.Equal(Same(missing, madeUp), Same(answer, real));
            NoLeak(answer.Body, i, id: true);
            return;
        }
        Assert.True(found(answer), $"{viewer} should be given the '{i.Role}' suggestion here, and got {answer.Status} {Cut(answer.Body)}");
        if (sight == Sight.OwnWithoutRows) NoLeak(answer.Body, i, id: false);
    }

    public static string Cut(string text) => text.Length > 700 ? text[..700] + "…" : text;

    /// <summary>
    /// A place that lists: every suggestion of the kind is looked for in what was sent. A hidden one is not there, by id or by any
    /// word of its rows; one the viewer sees and the list <paramref name="shows"/> is there.
    /// </summary>
    public void Listed(string bytes, Func<Instance, bool> shows, Func<Instance, Sight>? sight = null)
    {
        foreach (var i in scenario.Instances.Values)
        {
            var s = (sight ?? See)(i);
            if (s == Sight.Hidden) { NoLeak(bytes, i, id: true); continue; }
            // The suggestions other cells act on may have moved on: looked for only where they must be absent.
            if (shows(i) && !i.Role.StartsWith("to-", StringComparison.Ordinal))
                Assert.True(Holds(bytes, i.Id), $"{viewer} should find the '{i.Role}' suggestion {i.Id} here: {Cut(bytes)}");
            if (s == Sight.OwnWithoutRows) NoLeak(bytes, i, id: false);
        }
    }

    /// <summary>A key of the same shape that names no row.</summary>
    public string NoSuchKey(string key) =>
        Regex.IsMatch(key, @"^\d+$") ? world.Key().ToString() : Regex.IsMatch(key, @",\d+$") ? Regex.Replace(key, @"\d+$", world.Key().ToString()) : key + "x";
}

/// <summary>A place: a way a person or an assistant learns of a suggestion or acts on it (a column of the grid).</summary>
public sealed record Place(string Name, Func<Probe, Task> Check)
{
    /// <summary>The viewers and row kinds the place has a cell for; by default every person's (not the assistants' tools).</summary>
    public Func<Viewer, Kind, bool> Applies { get; init; } = (v, _) => v != AgentForB;
}

public static class Places
{
    private const string A = "/vetoable/audit", R = "/vetoable/records", Runs = "/vetoable/agents/runs", Chat = "/vetoable/agents/chat/conversations";
    private static readonly string[] Waiting = [Pending, Nomad, TakeBack, ToApprove, ToReject, ToWithdraw];
    private static readonly string[] Open = [.. Waiting, Approved, ToApply];
    private static readonly string[] Done = [Applied, Rejected, ToTakeBack, TakenBack, NomadApplied];

    private static bool OfAssistants(Viewer v, Kind _) => v.Agent;
    private static bool HasTakeBack(Viewer v, Kind k) => v != AgentForB && k.NoTakeBack is null;

    private static Place Card(string name, string role) => new(name, p => p.ById(role, id => p.World.Get(p.Viewer, $"{P}/{id}")));

    /// <summary>What only an auditor reads, whole (limits: a global right a row scope does not narrow): everyone else is refused, so sent nothing.</summary>
    private static Sight OfTheLog(Probe p) => p.Viewer.Audits ? Sight.Full : Sight.Hidden;

    private static Place List(string name, string query, Func<Probe, Instance, bool> shows, int pages = 400) => new(name, async p =>
        p.Listed(await p.World.Cached(p.Viewer, name, () => p.World.Walk(p.Viewer, $"{P}?{query}", pages)), i => shows(p, i)));

    private static Place Stream(string name, Func<Probe, Task<string>> bytes, bool live = false) => new(name, async p =>
    {
        var sent = await bytes(p);
        // The author whose scope moved held every tenant's rows (and holds the right) while they proposed: a stream open through those
        // moments said what was true then. For them the live stream is held to the rows' words only, never to which ids it named.
        // And a stream that was open while a delete was approved and applied said what was true at each moment: for a kind that is
        // hidden once its row is gone, the suggestion's events until then are right, and so is their absence.
        bool SeenUntilGone(Instance i) => live && p.Kind.UnreadableOnceGone && i.Applied && p.See(i) == Sight.Hidden && p.See(i with { Applied = false }) != Sight.Hidden;
        if (live && p.Viewer == MovedAuthor) p.Listed(sent, i => i.Author == MovedAuthor.Id, i => p.See(i) == Sight.Hidden ? Sight.OwnWithoutRows : p.See(i));
        else if (live && p.Kind.UnreadableOnceGone) p.Listed(sent, i => !SeenUntilGone(i), i => SeenUntilGone(i) ? Sight.OwnWithoutRows : p.See(i));
        else p.Listed(sent, _ => true);
        // What a stream may say at all: ready, a suggestion's or a question's event, a ping, and the id-only block of what was passed over -
        // a number and nothing else (limits: the gap it leaves is known).
        foreach (var block in sent.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Where(b => !b.StartsWith("40", StringComparison.Ordinal)))
            Assert.Matches(@"^(id: \d+\nevent: (ready|changeset|question)\ndata: \{[^\n]*\}|id: \d+|: ping)\n?$", block);
    });

    /// <summary>Deciding and applying over HTTP. Hidden: the answer of a made-up id, and nothing moved. Seen: the endpoint knows it (a real decision by the one who may, on a suggestion of its own).</summary>
    private static Place Http(string verb, string role, Viewer decides, object? body = null, Func<Kind, bool>? possible = null) => new($"http:{verb}", async p =>
    {
        var i = p.Scenario[role];
        Task<(int, string)> Post(string id, string? ifMatch = null) => p.World.Send(p.Viewer, HttpMethod.Post, $"{P}/{id}/{verb}", body ?? new { }, ifMatch);
        if (p.See(i) == Sight.Hidden)
        {
            var before = await p.World.Stored(i.Id);
            await p.ById(role, id => Post(id));
            var after = await p.World.Stored(i.Id);
            Assert.Equal((before.Version, before.Status), (after.Version, after.Status));
        }
        else if (p.Viewer == decides && possible?.Invoke(p.Kind) != false)
        {
            var own = await p.World.Make(p.Kind, role);
            var (status, text) = await Post(own.Id.ToString());
            Assert.True(status == 200, $"{p.Viewer} may {verb} it: {status} {Probe.Cut(text)}");
        }
        else
        {
            var (status, text) = await Post(i.Id.ToString(), "\"v999999\""); // a version it never had: nothing is decided, but the suggestion is known
            Assert.True(status is 412 or 403 or 409 or 422, $"{p.Viewer} sees it, so {verb} must not answer as for a missing one: {status} {Probe.Cut(text)}");
        }
    });

    /// <summary>The same through the service, as a host's own code or the Blazor component calls it: for one who does not see the suggestion no action succeeds.</summary>
    private static Place Service(string verb, string role, Viewer decides, Func<ChangeSetService, Guid, Principal, Task<ChangeSet>> act, Func<Kind, bool>? possible = null) => new($"service:{verb}", async p =>
    {
        var service = p.World.Shop.Services.GetRequiredService<ChangeSetService>();
        if (p.Viewer == decides && p.See(p.Scenario[role]) != Sight.Hidden)
        {
            var own = await p.World.Make(p.Kind, role);
            await act(service, own.Id, p.World.PrincipalOf(p.Viewer));
            return;
        }
        var i = p.Scenario[role];
        var before = await p.World.Stored(i.Id);
        await Assert.ThrowsAnyAsync<VetoableException>(() => act(service, i.Id, p.World.PrincipalOf(p.Viewer)));
        var after = await p.World.Stored(i.Id);
        Assert.Equal((before.Version, before.Status), (after.Version, after.Status));
    })
    {
        // For one who sees it without being the one who decides here, the service's answer is not about visibility: no cell.
        Applies = (v, k) => v != AgentForB && (Hides(v, k, role) || v == decides && possible?.Invoke(k) != false),
    };

    /// <summary>The rule for the suggestion a deciding place acts on (Sam's, applied when it is to be taken back), known before the world is built.</summary>
    private static bool Hides(Viewer v, Kind k, string role) =>
        VisibilityGrid.Rule(v, k, new Instance(role, Guid.Empty, Author.Id, new("", new { }, [], [], []), role == ToTakeBack)) == Sight.Hidden;

    private static bool CanBeTakenBack(Kind k) => k.NoTakeBack is null;

    /// <summary>The records a place can be asked about: the rows the waiting suggestion changes or deletes, and the rows the applied one left (those it created, by their real keys).</summary>
    private static async Task<List<(Instance Of, RecordRef Record)>> Records(Probe p)
    {
        var (waiting, applied) = (p.The(Pending), p.Scenario[Applied]);
        var rows = (await p.World.Stored(waiting.Id)).Diff.Changes.Where(c => c.Kind != ChangeKind.Added).Select(c => (waiting, new RecordRef(c.Entity, c.Key)))
            .Concat((await p.World.Stored(applied.Id)).AppliedDiff!.Changes.Where(c => c.Kind != ChangeKind.Deleted).Select(c => (applied, new RecordRef(c.Entity, c.Key)))).ToList();
        Assert.NotEmpty(rows);
        return rows;
    }

    private static async Task Records(Probe p, string path, Func<string, bool> empty)
    {
        foreach (var (i, record) in await Records(p))
        {
            Task<(int Status, string Body)> Ask(string key) => p.World.Get(p.Viewer, $"{R}/{Uri.EscapeDataString(record.Entity)}/{path}?key={Uri.EscapeDataString(key)}");
            var (answer, missingKey) = (await Ask(record.Key), p.NoSuchKey(record.Key));
            if (p.See(i) == Sight.Full)
            {
                Assert.True(answer.Status == 200 && Probe.Holds(answer.Body, i.Id), $"{p.Viewer} should find the '{i.Role}' suggestion on {record.Entity} {record.Key}: {answer.Status} {Probe.Cut(answer.Body)}");
                continue;
            }
            var own = p.See(i) == Sight.OwnWithoutRows; // under a record that is theirs, their own suggestion is there - without the other rows
            p.NoLeak(answer.Body, i, id: !own, keys: false); // the key is the asker's own words
            // Either the record itself is not theirs (the answer of a key that names nothing), or it is and holds no suggestion for them.
            if (answer.Status != 200) Assert.Equal(Probe.Same(await Ask(missingKey), missingKey), Probe.Same(answer, record.Key));
            else if (!own) Assert.True(empty(answer.Body), $"{p.Viewer} does not see the '{i.Role}' suggestion, so {record.Entity} {record.Key} counts none: {Probe.Cut(answer.Body)}");
        }
    }

    private static bool HasRows(Kind k) => !k.Name.StartsWith("2-", StringComparison.Ordinal) && !k.Name.StartsWith("9-added", StringComparison.Ordinal)
                                           && !k.Name.StartsWith("16-", StringComparison.Ordinal); // not an entity an assistant can name

    private static bool RowIsTheirs(Viewer v, Kind k) => k.Owners.Length == 0 || v.Tenant == Qc;

    public static readonly Place[] All =
    [
        // ---- the lists, their views, cursors and filters ----
        List("list:all", "view=all&limit=100", (_, i) => Open.Contains(i.Role)),
        List("list:waiting-for-me", "view=waiting-for-me&limit=100", (p, i) => Waiting.Contains(i.Role) && p.Viewer.Approves && p.Viewer.Id != i.Author && p.See(i) == Sight.Full),
        List("list:mine", "view=mine&limit=100", (p, i) => Open.Contains(i.Role) && p.Viewer.Id == i.Author),
        List("list:done", "view=all&limit=100&status=Applied,Rejected,Withdrawn,Expired,Stale,Failed,Reverted", (_, i) => Done.Contains(i.Role)),
        List("list:cursors-page-by-page", "view=all&status=Approved&limit=1", (_, i) => i.Role == Approved, pages: 2000),
        new("list:by-record", async p =>
        {
            foreach (var (i, record) in await Records(p))
            {
                var page = (await p.World.Get(p.Viewer, $"{P}?record={Uri.EscapeDataString($"{record.Entity}:{record.Key}")}&status=Pending,Applied")).Body;
                if (p.See(i) == Sight.Full) Assert.True(Probe.Holds(page, i.Id), $"{p.Viewer} should find the '{i.Role}' suggestion under {record.Entity} {record.Key}: {Probe.Cut(page)}");
                else p.NoLeak(page, i, id: p.See(i) == Sight.Hidden, keys: false);
            }
        }),

        // ---- one suggestion: its card in every state, its questions ----
        new("card:waiting", async p =>
        {
            await p.ById(Pending, id => p.World.Get(p.Viewer, $"{P}/{id}"));
            if (p.See(p.The(Pending)) != Sight.Full) return;
            // The control of every "was sent nothing" in the grid: the words looked for are the ones a card shows to someone who sees the rows.
            var (card, plan) = ((await p.World.Get(p.Viewer, $"{P}/{p.The(Pending).Id}")).Body, p.The(Pending).Plan);
            Assert.Contains(plan.Keys.Concat(plan.Values), marker => card.Contains(marker, StringComparison.Ordinal));
        }),
        new("card:says-rows-are-hidden", async p =>
        {
            var card = (await p.World.Get(p.Viewer, $"{P}/{p.The(Pending).Id}")).Body;
            Assert.Contains("\"hasChangesYouCannotSee\":true", card);
            Assert.Contains("\"canApprove\":false", card);
        }) { Applies = (v, k) => v == MovedAuthor && k.Owners.Contains(Qc) },
        Card("card:applied", Applied),
        // A button is the service's promise: it is offered exactly when the click would be accepted - the right AND every row (ADR 0006).
        // The author whose scope moved holds the right and reads their own card, so a button offered by the right alone shows here.
        new("card:buttons-are-what-the-service-accepts", async p =>
        {
            foreach (var role in new[] { Pending, Nomad, Applied, NomadApplied, TakeBack })
            {
                if (!p.Scenario.Instances.TryGetValue(role, out var i) || p.See(i) == Sight.Hidden) continue;
                var card = JsonDocument.Parse((await p.World.Get(p.Viewer, $"{P}/{i.Id}")).Body).RootElement;
                var decides = p.Viewer.Approves && p.See(i) == Sight.Full;
                var waiting = role is Pending or Nomad or TakeBack;
                Assert.True(card.GetProperty("canApprove").GetBoolean() == (waiting && decides && p.Viewer.Id != i.Author), $"canApprove on the '{role}' card of {p.Viewer}: {Probe.Cut(card.GetRawText())}");
                Assert.True(card.GetProperty("canRevert").GetBoolean() == (!waiting && decides), $"canRevert on the '{role}' card of {p.Viewer}: {Probe.Cut(card.GetRawText())}");
                if (role != Applied || !card.GetProperty("canRevert").GetBoolean()) continue;
                if (!card.GetProperty("canTakeBack").GetBoolean())
                {
                    // The right, but no way back the app knows: said in words on the card, before anyone clicks.
                    Assert.True(p.Kind.NoTakeBack is not null && card.GetProperty("noTakeBack").GetProperty("text").GetString() is { Length: > 0 },
                        $"no take-back offered to {p.Viewer} on a kind that has one, or no words why: {Probe.Cut(card.GetRawText())}");
                    continue;
                }
                // Offered: then the click is accepted (on a suggestion of its own, so nothing the other cells read moves).
                var own = await p.World.Make(p.Kind, Applied);
                var (status, body) = await p.World.Send(p.Viewer, HttpMethod.Post, $"{P}/{own.Id}/revert", new { });
                Assert.True(status == 200, $"{p.Viewer} was offered the take-back and it answered {status} {Probe.Cut(body)}");
            }
        }) { Applies = (v, _) => v is { Agent: false, Customer: false } },
        Card("card:rejected-with-its-reason", Rejected),
        new("card:take-back-naming-the-original", async p =>
        {
            await p.ById(TakeBack, id => p.World.Get(p.Viewer, $"{P}/{id}"));
            var card = (await p.World.Get(p.Viewer, $"{P}/{p.Scenario[TakeBack].Id}")).Body;
            if (p.See(p.Scenario[TakenBack]) == Sight.Hidden) p.NoLeak(card, p.Scenario[TakenBack], id: true); // revertOf, the title: nothing of an original they do not see
        }) { Applies = HasTakeBack },
        new("questions:read", p => p.ById(Pending, id => p.World.Get(p.Viewer, $"{P}/{id}/questions"), found: a => a.Status == 200 && a.Body.Contains("\"text\":\"why", StringComparison.Ordinal))),
        new("questions:ask", p => p.ById(Pending, id => p.World.Send(p.Viewer, HttpMethod.Post, $"{P}/{id}/questions", new { id = Guid.NewGuid(), text = "is it right?" }), found: a => a.Status == 200)),

        // ---- the record's badge (its counts) and history ----
        new("record:badge-counts", p => Records(p, "summary", body => body.Contains("\"waiting\":0,\"approved\":0", StringComparison.Ordinal) && body.Contains("\"lastChangeId\":null", StringComparison.Ordinal))),
        new("record:history", p => Records(p, "history", body => body.Contains("\"items\":[]", StringComparison.Ordinal))),

        // ---- the audit log: one suggestion's entries for who sees it; the whole log, its export and its check for auditors only ----
        new("audit:of-one-suggestion", p => p.ById(Applied, id => p.World.Get(p.Viewer, $"{A}?changeSet={id}"), sight: p.Viewer.Audits ? Sight.Full : null)),
        new("audit:verify-one-suggestion", p => p.ById(Applied, id => p.World.Get(p.Viewer, $"{A}/verify?changeSet={id}"), sight: p.Viewer.Audits ? Sight.Full : null, found: a => a.Status == 200)),
        new("audit:whole-log", async p => p.Listed(await p.World.Cached(p.Viewer, "audit", () => p.World.Walk(p.Viewer, $"{A}?limit=500")), _ => true, _ => OfTheLog(p))),
        new("audit:by-actor", async p => p.Listed(await p.World.Cached(p.Viewer, "audit:actor", () => p.World.Walk(p.Viewer, $"{A}?actor={Author.Id}&limit=500")), i => i.Author == Author.Id, _ => OfTheLog(p))),
        new("audit:by-record", async p =>
        {
            foreach (var (i, record) in await Records(p))
            {
                var page = await p.World.Walk(p.Viewer, $"{A}?record={Uri.EscapeDataString($"{record.Entity}:{record.Key}")}&limit=500");
                if (p.Viewer.Audits) Assert.True(Probe.Holds(page, i.Id), $"the auditor reads the whole log: {Probe.Cut(page)}");
                else p.NoLeak(page, i, id: true);
            }
        }),
        new("audit:export", async p => p.Listed(await p.World.Cached(p.Viewer, "audit:export", async () => { var (s, b) = await p.World.Get(p.Viewer, $"{A}/export"); return $"{s} {b}"; }), _ => true, _ => OfTheLog(p))),
        new("audit:verify-whole-log", async p =>
        {
            var checkedLog = await p.World.Cached(p.Viewer, "audit:verify", async () => { var (s, b) = await p.World.Get(p.Viewer, $"{A}/verify"); return $"{s} {b}"; });
            Assert.StartsWith(p.Viewer.Audits ? "200 " : p.Viewer.Customer || p.Viewer.Agent ? "401 " : "403 ", checkedLog);
            // The check's output is counts and what is broken: no suggestion is named in a log that verifies, to anyone.
            foreach (var i in p.Scenario.Instances.Values) p.NoLeak(checkedLog, i, id: true);
        }),

        // ---- the live event stream ----
        Stream("stream:live", p => Task.FromResult(p.World.Live[p.Viewer.Name]), live: true),
        Stream("stream:resumed-with-Last-Event-ID", p => Task.FromResult(p.World.Resumed[p.Viewer.Name])),
        Stream("stream:caught-up-from-the-log", p => p.World.CaughtUp(p.Viewer, byQuery: false)),
        Stream("stream:resumed-by-query-parameter", p => p.World.CaughtUp(p.Viewer, byQuery: true)),

        // ---- the review record: reasons follow the rule; its counts are a global right (who-can-do-what "How the assistant is doing") ----
        new("review-record:reasons", async p =>
        {
            var record = await p.World.Cached(p.Viewer, "review", async () => { var (s, b) = await p.World.Get(p.Viewer, "/vetoable/review-record"); return $"{s} {b}"; });
            var i = p.Scenario[Rejected];
            if (!p.Viewer.Reviews || p.See(i) == Sight.Hidden) { p.NoLeak(record, i, id: true); return; }
            Assert.True(Probe.Holds(record, i.Id) && record.Contains(i.Plan.Values[^1], StringComparison.Ordinal), $"{p.Viewer} should read the reason given for {i.Id}: {Probe.Cut(record)}");
        }),
        new("review-record:counts", async p =>
        {
            var record = await p.World.Cached(p.Viewer, "review", async () => { var (s, b) = await p.World.Get(p.Viewer, "/vetoable/review-record"); return $"{s} {b}"; });
            if (!p.Viewer.Reviews) { Assert.Matches("^40[13] ", record); return; }
            // The right is over the whole record: the counts hold every assistant's suggestions, whoever asked (limits: not narrowed by a row scope).
            var row = JsonDocument.Parse(record[4..]).RootElement.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("action").GetString() == p.Scenario[Rejected].Plan.Action);
            Assert.True(row.GetProperty("rejected").GetInt32() >= 1);
        }),

        // ---- an assistant's runs and conversations: the person's own; every run for an operator (limits: a global right); a conversation for nobody else ----
        new("assistant-run:steps-of-anothers-run", p => RunOf(p, id => $"{Runs}/{id}", p.Viewer == Everything || p.Viewer.Operates)),
        new("assistant-run:list", async p => InList(p, await p.World.Cached(p.Viewer, "runs", () => p.World.Walk(p.Viewer, $"{Runs}?limit=100")), p.Viewer == Everything || p.Viewer.Operates)),
        new("assistant-run:list-by-suggestion", async p =>
            InList(p, (await p.World.Get(p.Viewer, $"{Runs}?changeSet={p.Scenario[Rejected].Id}")).Body, p.Viewer == Everything || p.Viewer.Operates)),
        new("chat:messages-of-anothers-conversation", p => RunOf(p, id => $"{Chat}/{id}/messages", p.Viewer == Everything)),
        new("chat:conversation-list", async p => InList(p, await p.World.Cached(p.Viewer, "chats", () => p.World.Walk(p.Viewer, $"{Chat}?limit=100")), p.Viewer == Everything)),

        // ---- the package seam ----
        new("seam:IVetoableVisibility.MaySee", async p =>
        {
            var i = p.The(Pending);
            using var scope = p.World.Shop.Services.CreateScope();
            var seam = scope.ServiceProvider.GetRequiredService<IVetoableVisibility>();
            Assert.Equal(p.See(i) != Sight.Hidden, await seam.MaySeeAsync(p.World.PrincipalOf(p.Viewer), i.Id));
        }),
        new("seam:IVetoableVisibility.Visible", async p =>
        {
            using var scope = p.World.Shop.Services.CreateScope();
            var seam = scope.ServiceProvider.GetRequiredService<IVetoableVisibility>();
            var all = p.Scenario.Instances.Values.ToList();
            var seen = await seam.VisibleAsync(p.World.PrincipalOf(p.Viewer), [.. all.Select(i => i.Id), Guid.NewGuid()]);
            Assert.Equal(all.Where(i => p.See(i) != Sight.Hidden).Select(i => i.Role).Order(), all.Where(i => seen.Contains(i.Id)).Select(i => i.Role).Order());
        }),

        // ---- deciding and applying: over HTTP, and through the service ----
        Http("approve", ToApprove, Everything),
        Http("reject", ToReject, Everything, new { reason = "no" }),
        Http("withdraw", ToWithdraw, Author),
        Http("apply", ToApply, Everything),
        Http("revert", ToTakeBack, Everything, possible: CanBeTakenBack) with { Name = "http:take-back" },
        Service("approve", ToApprove, Everything, (s, id, who) => s.ApproveAsync(id, who)),
        Service("reject", ToReject, Everything, (s, id, who) => s.RejectAsync(id, who, "no")),
        Service("withdraw", ToWithdraw, Author, (s, id, who) => s.WithdrawAsync(id, who)),
        Service("apply", ToApply, Everything, (s, id, who) => s.ApplyAsync(id, who)),
        Service("take-back", ToTakeBack, Everything, (s, id, who) => s.ProposeRevertAsync(id, who), CanBeTakenBack),

        // ---- asking for the change oneself: a row outside one's scope is not one's to change either (ADR 0006 §2, writes) ----
        new("http:propose-the-change", async p =>
        {
            var plan = p.Kind.Seed(p.World);
            var (status, body) = await p.World.Send(p.Viewer, HttpMethod.Post, P, new { action = plan.Action, arguments = plan.Args });
            if (VisibilityGrid.AssistantMay(p.Viewer, p.Kind)) { Assert.True(status == 201, $"{status} {Probe.Cut(body)}"); return; }
            Assert.True(status is >= 400 and < 500, $"{p.Viewer} proposed a change to rows outside their scope: {status} {Probe.Cut(body)}");
            var own = JsonSerializer.Serialize(plan.Args);
            foreach (var value in plan.Values.Where(v => !own.Contains(v, StringComparison.Ordinal))) Assert.DoesNotContain(value, body);
        }) { Applies = (v, _) => v == GridWorld.A || v == B },

        // ---- an assistant acting for a person: its tools over MCP, and the built-in assistant's own conversation ----
        new("assistant:get-a-row", async p =>
        {
            foreach (var row in p.Scenario[Pending].Plan.Rows)
            {
                Task<string> Get(string key) => p.World.Tool(p.Viewer, "get", new { entity = row.Entity, key });
                var (answer, missing) = (await Get(row.Key), p.NoSuchKey(row.Key));
                if (RowIsTheirs(p.Viewer, p.Kind)) { Assert.DoesNotContain("Not found", answer); continue; }
                Assert.Equal((await Get(missing)).Replace(missing, "<asked>"), answer.Replace(row.Key, "<asked>"));
                p.NoLeak(answer, p.Scenario[Pending], id: true, keys: false);
            }
        }) { Applies = (v, k) => v.Agent && HasRows(k) },
        new("assistant:query-rows", async p =>
        {
            foreach (var row in p.Scenario[Pending].Plan.Rows.Where(r => int.TryParse(r.Key, out _)))
            {
                var found = await p.World.Tool(p.Viewer, "query", new { entity = row.Entity, filters = new[] { new { field = "Id", op = "eq", value = int.Parse(row.Key) } } });
                if (RowIsTheirs(p.Viewer, p.Kind)) Assert.Contains(row.Key, found);
                else { Assert.Equal("[]", found); }
                var every = await p.World.Tool(p.Viewer, "query", new { entity = row.Entity, orderBy = "Id", descending = true, limit = 50 });
                if (!RowIsTheirs(p.Viewer, p.Kind)) foreach (var i in p.Scenario.Instances.Values) p.NoLeak(every, i, id: true);
            }
        }) { Applies = (v, k) => v.Agent && HasRows(k) && !k.Name.StartsWith("9-", StringComparison.Ordinal) },
        new("assistant:propose-the-change", async p =>
        {
            var plan = p.Kind.Seed(p.World);
            var answer = await p.World.Tool(p.Viewer, ToolName(plan.Action), plan.Args);
            if (VisibilityGrid.AssistantMay(p.Viewer, p.Kind)) { Assert.Contains("changeSetId", answer); return; }
            Assert.DoesNotContain("changeSetId", answer);
            foreach (var value in plan.Values.Where(v => !JsonSerializer.Serialize(plan.Args).Contains(v, StringComparison.Ordinal))) Assert.DoesNotContain(value, answer); // not its own words back
        }) { Applies = OfAssistants },
        new("assistant:status-of-the-suggestion", async p =>
        {
            var (i, madeUp) = (p.Scenario[Pending], Guid.NewGuid());
            Task<string> Status(Guid id) => p.World.Tool(p.Viewer, "vetoable_changeset_status", new { changeSetId = id.ToString() });
            Assert.Equal((await Status(madeUp)).Replace(madeUp.ToString(), "<asked>"), (await Status(i.Id)).Replace(i.Id.ToString(), "<asked>")); // not its own: no assistant reads another's
        }) { Applies = OfAssistants },
        new("assistant:describe", async p =>
        {
            var said = await p.World.Tool(p.Viewer, "describe_model", new { });
            foreach (var entity in p.Scenario[Pending].Plan.Rows.Select(r => r.Entity).Distinct()) said += await p.World.Tool(p.Viewer, "describe_entity", new { entity });
            foreach (var i in p.Scenario.Instances.Values) p.NoLeak(said, i, id: true);
        }) { Applies = OfAssistants },
        new("assistant:own-conversation-and-run-steps", p =>
        {
            var (sent, plan) = p.Scenario.OwnRuns[p.Viewer.Id];
            if (VisibilityGrid.AssistantMay(p.Viewer, p.Kind)) { Assert.Contains("\"kind\":\"change-ref\"", sent); return Task.CompletedTask; }
            Assert.DoesNotContain("\"kind\":\"change-ref\"", sent);
            var own = JsonSerializer.Serialize(plan.Args);
            if (RowIsTheirs(p.Viewer, p.Kind)) return Task.CompletedTask; // it read its person's own rows; only the change was refused
            foreach (var value in plan.Values.Where(v => !own.Contains(v, StringComparison.Ordinal))) Assert.DoesNotContain(value, sent); // what its tools returned: none of the row
            Assert.DoesNotContain("\"Id\\u0022:", sent); // no row came back from get or query
            return Task.CompletedTask;
        }) { Applies = OfAssistants },
    ];

    /// <summary>The run of the assistant that acted for Marcus and read QC's rows, asked for by its id.</summary>
    private static async Task RunOf(Probe p, Func<string, string> path, bool theirs)
    {
        var (run, madeUp, i) = (p.Scenario.RunId!, "c_" + Guid.NewGuid().ToString("N")[..22], p.Scenario[Rejected]);
        var (answer, missing) = (await p.World.Get(p.Viewer, path(run)), await p.World.Get(p.Viewer, path(madeUp)));
        if (theirs) { Assert.True(answer.Status == 200, $"{answer.Status} {Probe.Cut(answer.Body)}"); return; }
        Assert.Equal(Probe.Same(missing, madeUp), Probe.Same(answer, run));
        p.NoLeak(answer.Body, i, id: true);
    }

    private static void InList(Probe p, string list, bool theirs)
    {
        var (run, i) = (p.Scenario.RunId!, p.Scenario[Rejected]);
        if (theirs) { Assert.Contains(run, list); return; }
        Assert.DoesNotContain(run, list);
        p.NoLeak(list, i, id: true);
    }
}
