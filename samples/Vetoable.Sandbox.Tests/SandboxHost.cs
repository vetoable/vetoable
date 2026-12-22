using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Vetoable.Sandbox.Tests;

/// <summary>The sandbox host as the SPA meets it: https, cookies kept per visitor, Production unless said otherwise.</summary>
public sealed class SandboxHost : IAsyncDisposable
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    public WebApplicationFactory<Program> App { get; }

    public SandboxHost(string environment = "Production", params (string Key, string Value)[] settings)
    {
        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("Sandbox:Enabled", "true");
            foreach (var (k, v) in settings) b.UseSetting(k, v);
        });
    }

    /// <summary>A browser tab of a new visitor: its own cookie jar, the SPA's X-Requested-With on every request.</summary>
    public HttpClient Visitor(bool csrfHeader = true)
    {
        var http = App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        if (csrfHeader) http.DefaultRequestHeaders.Add("X-Requested-With", "fetch");
        return http;
    }

    /// <summary>
    /// One of the library's windows signed in as a person of this visitor's cell: their token (from the session answer), no
    /// cookie - exactly what @vetoable/elements sends. A new cell (reset) needs a new window.
    /// </summary>
    public async Task<HttpClient> WindowAsync(HttpClient visitor, string person)
    {
        var session = await Json(await visitor.PostAsync("/sandbox/session", null));
        var window = App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        window.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.GetProperty("tokens").GetProperty(person).GetString());
        window.DefaultRequestHeaders.Add("X-Vetoable-Request", "1");
        return window;
    }

    /// <summary>A visitor with a fresh cell.</summary>
    public async Task<HttpClient> SessionAsync()
    {
        var http = Visitor();
        (await http.PostAsync("/sandbox/session", null)).EnsureSuccessStatusCode();
        return http;
    }

    /// <summary>A request as one of the people, with the header the library demands on writes that ride on a cookie (ADR 0015 §4).</summary>
    public static HttpRequestMessage As(string person, HttpMethod method, string path, object? body = null, bool vetoableHeader = true)
    {
        var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        req.Headers.Add("X-Sandbox-As", person);
        if (vetoableHeader) req.Headers.Add("X-Vetoable-Request", "1");
        return req;
    }

    public static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text.Length == 0 ? "null" : text).RootElement.Clone();
    }

    public static Task<JsonElement> StateAsync(HttpClient http) => GetAsync(http, "/sandbox/state");

    public static async Task<JsonElement> GetAsync(HttpClient http, string path)
    {
        var res = await http.GetAsync(path);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"GET {path}: {(int)res.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    public const string VaseComplaint = "The vase arrived broken. I want my money back.";

    /// <summary>Files a complaint through the chat (the main story by default) and waits for the assistant's proposal.</summary>
    public static async Task<Guid> ProposedRefundAsync(HttpClient http, decimal amount = 49.90m, int order = 10249, string text = VaseComplaint)
    {
        var complaint = await ComplainAsync(http, amount, order, text);
        var state = await UntilAsync(http, s => Steps(s, complaint).Any(f => f.GetProperty("step").GetString() == "proposed"), "the proposal");
        return Guid.Parse(Steps(state, complaint).First(f => f.GetProperty("step").GetString() == "proposed").GetProperty("changesetId").GetString()!);
    }

    /// <summary>Through the shop chat, as the story does: a named item becomes a refund for that item (its order line).</summary>
    public static async Task<Guid> ChatProposedAsync(HttpClient http, string text = VaseComplaint, int order = 10249)
    {
        var res = await http.PostAsJsonAsync("/sandbox/chat", new { orderId = order, text });
        var answer = await Json(res);
        Assert.True(answer.GetProperty("understood").GetBoolean(), answer.ToString());
        var complaint = answer.GetProperty("complaintId").GetInt32().ToString();
        var state = await UntilAsync(http, s => Steps(s, complaint).Any(f => f.GetProperty("step").GetString() == "proposed"), "the proposal");
        return Guid.Parse(Steps(state, complaint).First(f => f.GetProperty("step").GetString() == "proposed").GetProperty("changesetId").GetString()!);
    }

    public static async Task<string> ComplainAsync(HttpClient http, decimal amount = 49.90m, int order = 10249, string text = VaseComplaint)
    {
        var res = await http.PostAsJsonAsync("/sandbox/complaints", new { orderId = order, amount, text });
        Assert.Equal(System.Net.HttpStatusCode.Accepted, res.StatusCode);
        return (await Json(res)).GetProperty("complaintId").GetInt32().ToString();
    }

    /// <summary>The assistant's feed entries for one complaint.</summary>
    public static IEnumerable<JsonElement> Steps(JsonElement state, string complaintId) =>
        state.GetProperty("feed").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "agentStep" && f.GetProperty("complaintId").GetString() == complaintId);

    public static JsonElement Card(JsonElement state, Guid id) =>
        state.GetProperty("changesets").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);

    public static IEnumerable<JsonElement> Emails(JsonElement state) =>
        state.GetProperty("feed").EnumerateArray().Where(f => f.GetProperty("kind").GetString() == "email");

    public static async Task<JsonElement> UntilAsync(HttpClient http, Func<JsonElement, bool> condition, string what)
    {
        for (var i = 0; i < 100; i++)
        {
            var state = await StateAsync(http);
            if (condition(state)) return state;
            await Task.Delay(100);
        }
        throw new TimeoutException("waited for: " + what);
    }

    public ValueTask DisposeAsync() => App.DisposeAsync();
}
