using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Vetoable.Sandbox.Tests;

/// <summary>
/// E6: the sandbox's back office is the library's own windows (@vetoable/elements) on the library's own API (MapVetoable). They
/// sign in as Priya, Nora or Marcus with a per-cell token; the shop's customers are never staff.
/// </summary>
public sealed class LibraryWindowsTests : IAsyncLifetime
{
    private readonly SandboxHost _host = new();
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _host.DisposeAsync();

    private async Task<(HttpClient Visitor, JsonElement Session)> OpenAsync()
    {
        var visitor = _host.Visitor();
        var session = await SandboxHost.Json(await visitor.PostAsync("/sandbox/session", null));
        return (visitor, session);
    }

    /// <summary>A window's client: no cookie, the person's token only (as the library sends it).</summary>
    private HttpClient Window(string token)
    {
        var http = _host.App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Add("X-Vetoable-Request", "1");
        return http;
    }

    [Fact]
    public async Task Each_person_gets_a_token_for_this_cell_and_the_library_knows_them_as_staff()
    {
        var (_, session) = await OpenAsync();
        var tokens = session.GetProperty("tokens");
        Assert.Equal(["marcus", "nora", "priya"], tokens.EnumerateObject().Select(t => t.Name).Order());
        var meta = await SandboxHost.Json(await Window(tokens.GetProperty("nora").GetString()!).GetAsync("/vetoable/meta"));
        Assert.Equal(("nora", true), (meta.GetProperty("me").GetProperty("id").GetString(), meta.GetProperty("me").GetProperty("staff").GetBoolean()));
        // MapVetoable(): every feature, the page's event stream included (it reads the request's store, here the cell's).
        foreach (var f in new[] { "changes", "records", "audit", "agentRuns", "agents", "chat", "events" })
            Assert.True(meta.GetProperty("features").GetProperty(f).GetBoolean(), f);
    }

    [Fact]
    public async Task A_token_reads_its_own_cell_and_a_shop_visitor_without_one_reads_nothing()
    {
        var (visitor, session) = await OpenAsync();
        await SandboxHost.ChatProposedAsync(visitor, "The vase arrived broken.");
        var list = await SandboxHost.Json(await Window(session.GetProperty("tokens").GetProperty("nora").GetString()!).GetAsync("/vetoable/changesets"));
        Assert.Contains("Refund", list.ToString());
        // The customer side of the shop (cookie, no person): the staff windows and the staff chat are closed.
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/vetoable/changesets")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsJsonAsync("/vetoable/agents/chat/conversations", new { })).StatusCode);
        // A token of another cell does not open this one; a forged token opens nothing.
        var (_, other) = await OpenAsync();
        var foreign = await SandboxHost.Json(await Window(other.GetProperty("tokens").GetProperty("nora").GetString()!).GetAsync("/vetoable/changesets"));
        Assert.DoesNotContain("Refund", foreign.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Window("forged").GetAsync("/vetoable/meta")).StatusCode);
    }

    [Fact]
    public async Task A_cookie_of_one_sandbox_with_a_token_of_another_is_400_and_reads_neither()
    {
        var (visitorA, _) = await OpenAsync();
        await SandboxHost.ChatProposedAsync(visitorA, "The vase arrived broken.");
        var (_, sessionB) = await OpenAsync();
        // A's cookie (its tab) with B's Nora: neither A's data under B's name nor B's data.
        var mixed = new HttpRequestMessage(HttpMethod.Get, "/vetoable/changesets");
        mixed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionB.GetProperty("tokens").GetProperty("nora").GetString());
        mixed.Headers.Add("X-Vetoable-Request", "1");
        var res = await visitorA.SendAsync(mixed);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("Refund", await res.Content.ReadAsStringAsync());
        var write = new HttpRequestMessage(HttpMethod.Post, $"/vetoable/changesets/{Guid.NewGuid()}/approve") { Content = JsonContent.Create(new { }) };
        write.Headers.Authorization = mixed.Headers.Authorization;
        write.Headers.Add("X-Vetoable-Request", "1");
        Assert.Equal(HttpStatusCode.BadRequest, (await visitorA.SendAsync(write)).StatusCode);
        // The same cookie with its own sandbox's token is fine.
        var (_, sessionA) = (visitorA, await SandboxHost.Json(await visitorA.PostAsync("/sandbox/session", null)));
        var own = new HttpRequestMessage(HttpMethod.Get, "/vetoable/changesets");
        own.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sessionA.GetProperty("tokens").GetProperty("nora").GetString());
        own.Headers.Add("X-Vetoable-Request", "1");
        Assert.Contains("Refund", await (await visitorA.SendAsync(own)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_assistants_prompt_names_the_amount_in_dollars()
    {
        var (visitor, session) = await OpenAsync();
        await SandboxHost.ChatProposedAsync(visitor);
        var priya = Window(session.GetProperty("tokens").GetProperty("priya").GetString()!);
        var runs = await SandboxHost.Json(await priya.GetAsync("/vetoable/agents/runs"));
        var id = runs.GetProperty("items")[0].GetProperty("id").GetString()!;
        var run = (await SandboxHost.Json(await priya.GetAsync($"/vetoable/agents/runs/{Uri.EscapeDataString(id)}"))).ToString();
        Assert.Contains("They ask to refund $49.90 for order 10249", run); // as a person writes it, never "49.9" (QA pass 7)
        Assert.DoesNotContain("refund 49.9 ", run);
    }

    /// <summary>One message to the staff chat as this window's person; the assistant's parts, as words.</summary>
    private static async Task<string> AskAsync(HttpClient window, string conversation, string text)
    {
        var turn = await SandboxHost.Json(await window.PostAsJsonAsync($"/vetoable/agents/chat/conversations/{conversation}/messages", new { clientMessageId = Guid.NewGuid().ToString("N"), text }));
        return string.Join(" | ", turn.GetProperty("messages").EnumerateArray().Where(m => m.GetProperty("role").GetString() == "assistant")
            .SelectMany(m => m.GetProperty("parts").EnumerateArray())
            .Select(p => $"{p.GetProperty("kind").GetString()}: {p.GetProperty("name").GetString()} {p.GetProperty("text").GetString()} {p.GetProperty("summary").GetString()}"));
    }

    [Fact]
    public async Task The_staff_chat_reads_dollar_amounts_and_never_offers_a_credit_raise_it_cannot_do()
    {
        var (_, session) = await OpenAsync();
        var priya = Window(session.GetProperty("tokens").GetProperty("priya").GetString()!);
        var conversation = (await SandboxHost.Json(await priya.PostAsJsonAsync("/vetoable/agents/chat/conversations", new { }))).GetProperty("id").GetString()!;
        // "$30" is thirty dollars (QA pass 6, P15): the assistant asks for the refund.
        var refund = await AskAsync(priya, conversation, "Refund $30 on order 10250, the box was crushed");
        Assert.Contains("refunds_issue", refund);
        Assert.DoesNotContain("raise a credit limit", refund);
        // This sandbox's assistant has no credit_raise: it says so, and never offers it.
        var credit = await AskAsync(priya, conversation, "raise the credit limit of Ernst Handel to 9000");
        Assert.Contains("can't change credit limits", credit);
        Assert.DoesNotContain("raise a credit limit", credit);
        var other = await AskAsync(priya, conversation, "hello");
        Assert.Contains("propose a refund", other);
        Assert.DoesNotContain("credit", other);
    }

    /// <summary>Opens /vetoable/events as a window does (token, no cookie) and hands back a reader of its blocks.</summary>
    private async Task<EventReader> StreamAsync(string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/vetoable/events");
        var res = await Window(token).SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);
        var reader = new EventReader(new StreamReader(await res.Content.ReadAsStreamAsync()));
        Assert.Equal("ready", (await reader.NextAsync(TimeSpan.FromSeconds(10)))?.Event);
        return reader;
    }

    [Fact]
    public async Task A_decision_reaches_Sams_list_by_the_stream()
    {
        var (visitor, session) = await OpenAsync();
        var tokens = session.GetProperty("tokens");
        var id = await SandboxHost.ChatProposedAsync(visitor);
        using var priya = await StreamAsync(tokens.GetProperty("priya").GetString()!);
        var approve = new HttpRequestMessage(HttpMethod.Post, $"/vetoable/changesets/{id}/approve") { Content = JsonContent.Create(new { }) };
        Assert.Equal(HttpStatusCode.OK, (await Window(tokens.GetProperty("nora").GetString()!).SendAsync(approve)).StatusCode);
        // Priya's page hears of her change by its id and version, then reads it with her own rights: approved.
        var e = await priya.UntilAsync(b => b.Event == "changeset" && b.Data.Contains(id.ToString()), TimeSpan.FromSeconds(15));
        Assert.NotNull(e);
        var mine = await SandboxHost.Json(await Window(tokens.GetProperty("priya").GetString()!).GetAsync("/vetoable/changesets?view=mine&status=Pending,Approved,Applied"));
        var item = mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.NotEqual("pending", item.GetProperty("status").GetString());
        // People by name (IVetoablePeople), never by sign-in id.
        var card = await SandboxHost.Json(await Window(tokens.GetProperty("priya").GetString()!).GetAsync($"/vetoable/changesets/{id}"));
        Assert.Equal("Priya Raman", card.GetProperty("authorName").GetString());
        Assert.Equal("Nora Lind", card.GetProperty("decisions")[0].GetProperty("approverName").GetString());
    }

    [Fact]
    public async Task A_cells_stream_never_carries_another_cells_changes()
    {
        var (a, sa) = await OpenAsync();
        var (b, sb) = await OpenAsync();
        using var streamA = await StreamAsync(sa.GetProperty("tokens").GetProperty("nora").GetString()!);
        using var streamB = await StreamAsync(sb.GetProperty("tokens").GetProperty("nora").GetString()!);
        var inB = await SandboxHost.ChatProposedAsync(b);
        // B's stream hears of B's change ...
        Assert.NotNull(await streamB.UntilAsync(e => e.Event == "changeset" && e.Data.Contains(inB.ToString()), TimeSpan.FromSeconds(15)));
        // ... A's does not, while A's own change does reach it (so A's stream is alive, not merely silent).
        var inA = await SandboxHost.ChatProposedAsync(a);
        var seen = new List<EventBlock>();
        Assert.NotNull(await streamA.UntilAsync(e => { seen.Add(e); return e.Event == "changeset" && e.Data.Contains(inA.ToString()); }, TimeSpan.FromSeconds(15)));
        Assert.DoesNotContain(seen, e => e.Data.Contains(inB.ToString()));
        Assert.NotEqual(inA, inB);
    }

    private sealed record EventBlock(string? Event, string Data);

    private sealed class EventReader(StreamReader reader) : IDisposable
    {
        public async Task<EventBlock?> NextAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            string? ev = null; var data = new System.Text.StringBuilder(); var any = false;
            try
            {
                while (await reader.ReadLineAsync(cts.Token) is { } line)
                {
                    if (line.Length == 0) { if (any) return new EventBlock(ev, data.ToString()); continue; }
                    if (line.StartsWith(':')) continue; // ping
                    any = true;
                    if (line.StartsWith("event: ")) ev = line["event: ".Length..];
                    else if (line.StartsWith("data: ")) data.Append(line["data: ".Length..]);
                }
            }
            catch (OperationCanceledException) { }
            return null;
        }

        public async Task<EventBlock?> UntilAsync(Func<EventBlock, bool> match, TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end)
            {
                if (await NextAsync(end - DateTime.UtcNow) is not { } e) return null;
                if (match(e)) return e;
            }
            return null;
        }

        public void Dispose() => reader.Dispose();
    }
}
