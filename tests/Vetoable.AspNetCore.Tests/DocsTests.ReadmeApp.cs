using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuickStart;
using Vetoable.EntityFrameworkCore;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// The README's quick start as an app: the registration of step 3, the trial sign-in as its snippets register it, the two
/// products of "No app yet?". What the README says a reader sees at each step is asserted here, in every environment.
/// </summary>
public partial class DocsTests
{
    private sealed class ReadmeApp(WebApplication app, SqliteConnection keep) : IAsyncDisposable
    {
        public WebApplication App => app;

        public HttpClient As(string? who = null, bool csrf = true)
        {
            var http = app.GetTestClient();
            if (who is not null) http.DefaultRequestHeaders.Add("X-Trial-User", who);
            if (csrf) http.DefaultRequestHeaders.Add("X-Vetoable-Request", "1");
            return http;
        }

        public decimal Price(int id)
        {
            using var scope = app.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<ShopContext>().Products.AsNoTracking().Single(p => p.Id == id).Price;
        }

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            await keep.DisposeAsync();
        }
    }

    /// <param name="signIn">"trial": the README's "No sign-in yet?" snippets; "none": a new webapi as it is before them; "unnamed": two schemes of the app's own and no default.</param>
    private static async Task<ReadmeApp> StartReadmeApp(string environment, string signIn = "trial")
    {
        var cs = $"Data Source=file:readme{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keep = new SqliteConnection(cs);
        keep.Open();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        foreach (var (who, i) in new[] { "marcus", "nora", "jordan" }.Select((w, i) => (w, i))) builder.Configuration[$"Vetoable:Approvers:{i}"] = who; // samples/QuickStart/appsettings.json
        builder.Services.AddDbContext<ShopContext>(o => o.UseSqlite(cs));
        // samples/QuickStart/Program.cs#quick-start
        builder.Services.AddScoped<CatalogService>();
        builder.Services.AddVetoable<ShopContext>(v => v.AddActions<CatalogService>());
        builder.Services.AddAuthorization(o => o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")));
        if (signIn == "trial") TrialSignInRegistration.Services(builder);
        if (signIn == "unnamed") builder.Services.AddAuthentication().AddCookie("staff").AddCookie("partners");

        var app = builder.Build();
        if (signIn == "trial") TrialSignInRegistration.Pipeline(app);
        if (signIn == "unnamed") { app.UseAuthentication(); app.UseAuthorization(); }
        app.MapVetoable();
        app.MapVetoableConsole();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
            db.Database.EnsureCreated();
            db.Products.AddRange(new Product { Name = "Mug", Price = 9 }, new Product { Name = "Lamp", Price = 40 });
            db.SaveChanges();
        }
        await app.StartAsync();
        return new ReadmeApp(app, keep);
    }

    private static readonly object NewPrice = new { action = "catalog.price", arguments = new { productId = 1, price = 12 } };

    /// <summary>
    /// "Development only: it does nothing in any other environment." The app with the README's trial sign-in starts outside
    /// Development (it used to stop with "Unable to resolve service for type IAuthenticationSchemeProvider"), signs nobody
    /// in whatever they send, has no /trial/{name}, and answers 401, never 500.
    /// </summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Outside_Development_the_trial_sign_in_does_nothing_never_throws_and_signs_nobody_in(string environment)
    {
        await using var shop = await StartReadmeApp(environment);
        var marcus = shop.As("marcus");
        marcus.DefaultRequestHeaders.Add("Cookie", "trial-user=marcus");

        var trial = await marcus.GetAsync("/trial/marcus");
        Assert.Equal(HttpStatusCode.NotFound, trial.StatusCode);
        Assert.False(trial.Headers.Contains("Set-Cookie"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await marcus.GetAsync("/vetoable/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await marcus.GetAsync("/vetoable/changesets")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await marcus.PostAsJsonAsync("/vetoable/changesets", NewPrice)).StatusCode);
        var page = await marcus.GetAsync("/vetoable");
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        Assert.Contains("Sign in to open this.", await page.Content.ReadAsStringAsync());
        Assert.Equal(9m, shop.Price(1));
    }

    /// <summary>
    /// The README's steps 5 to 7 in its own order, with the answers it shows: /meta, the suggestion with two approvals, Marcus
    /// and Nora approve and the Mug costs 12; Nora takes it back, cannot approve her own, Marcus and Jordan do, and it is 9 again.
    /// </summary>
    [Fact]
    public async Task In_Development_the_quick_start_answers_what_the_README_shows()
    {
        await using var shop = await StartReadmeApp("Development");
        var readme = Read("README.md");

        var meta = await shop.As("priya").GetStringAsync("/vetoable/meta");
        const string shown = """{"apiVersion":"0.1.0","me":{"id":"priya","name":"priya","kind":"person","staff":true},"features":{"changes":true,""";
        Assert.Contains("# " + shown + "...", readme);
        Assert.StartsWith(shown, meta);

        // Step 6: the body is the README's price.json, sent with the README's own command.
        var body = System.Text.RegularExpressions.Regex.Match(readme, "`price\\.json`[^`]*```json\n(?<json>[^\n]+)\n```").Groups["json"].Value;
        Assert.Equal(JsonSerializer.Serialize(NewPrice), body);
        Assert.Contains("\ncurl -s -X POST http://localhost:5178/vetoable/changesets -H \"X-Trial-User: priya\" -H \"Content-Type: application/json\" -H \"X-Vetoable-Request: 1\" -d \"@price.json\"\n", readme);
        var asked = await shop.As("priya").PostAsync("/vetoable/changesets", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, asked.StatusCode);
        var answer = await asked.Content.ReadAsStringAsync();
        var card = JsonDocument.Parse(answer).RootElement;
        // the line the README shows, piece by piece between its "..." marks
        Assert.Contains(",\"action\":\"catalog.price\",\"status\":\"Pending\",\"author\":\"priya\",\"initiator\":\"Human\",\"requiredApprovals\":2,\"approvals\":0,", answer);
        Assert.Matches("\"whyYou\":\\{\"code\":[^}]*\\},\"text\":\"It moves money, so it needs 2 approvals\\.\"\\}", answer);
        Assert.Equal(("catalog.price", "Pending", 2, 0), (card.GetProperty("action").GetString(), card.GetProperty("status").GetString(),
            card.GetProperty("requiredApprovals").GetInt32(), card.GetProperty("approvals").GetInt32()));
        Assert.Equal("It moves money, so it needs 2 approvals.", card.GetProperty("whyYou").GetProperty("text").GetString());
        Assert.Contains("""# {"id":"...","action":"catalog.price","status":"Pending","author":"priya","initiator":"Human","requiredApprovals":2,"approvals":0,... "whyYou":{...,"text":"It moves money, so it needs 2 approvals."} ...}""", readme);
        var id = card.GetProperty("id").GetGuid();

        // "open http://localhost:5178/trial/marcus": signs in by a cookie and opens the console
        var trial = await shop.As().GetAsync("/trial/marcus");
        Assert.Equal((HttpStatusCode.Redirect, "/vetoable"), (trial.StatusCode, trial.Headers.Location!.ToString()));
        Assert.StartsWith("trial-user=marcus", trial.Headers.GetValues("Set-Cookie").Single());
        var console = shop.As();
        console.DefaultRequestHeaders.Add("Cookie", "trial-user=marcus");
        var page = await console.GetAsync("/vetoable");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<vetoable-console", await page.Content.ReadAsStringAsync());

        async Task<JsonElement> Decide(string who, Guid change, string what, HttpStatusCode expect = HttpStatusCode.OK)
        {
            var answer = await shop.As(who).PostAsync($"/vetoable/changesets/{change}/{what}", null);
            Assert.Equal(expect, answer.StatusCode);
            return JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
        }
        Assert.Equal("Pending", (await Decide("marcus", id, "approve")).GetProperty("status").GetString());
        Assert.Equal("Applied", (await Decide("nora", id, "approve")).GetProperty("status").GetString());
        Assert.Equal(12m, shop.Price(1));

        // Step 7. The take back is a new suggestion with two approvals again; its asker cannot give one.
        var back = await Decide("nora", id, "revert");
        var backId = back.GetProperty("id").GetGuid();
        Assert.Equal(2, back.GetProperty("requiredApprovals").GetInt32());
        await Decide("nora", backId, "approve", HttpStatusCode.Forbidden);
        await Decide("marcus", backId, "approve");
        Assert.Equal("Applied", (await Decide("jordan", backId, "approve")).GetProperty("status").GetString());
        Assert.Equal(9m, shop.Price(1));
    }

    /// <summary>
    /// The rows of "If something goes wrong" that name an HTTP answer, as the app gives them. Nobody signed in: 401 with the
    /// words on the API, a 401 on the page. A write without the header: 403 csrf-header-missing. If-Match is optional on every
    /// decision (ADR 0015 §5): without it a take back goes through; a malformed one is the 400 the row quotes.
    /// </summary>
    [Fact]
    public async Task The_troubleshooting_rows_quote_what_the_app_answers()
    {
        await using var shop = await StartReadmeApp("Development");
        var readme = Read("README.md");

        var nobody = await shop.As().GetAsync("/vetoable/meta");
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Equal("Sign in as a person to use this.", JsonDocument.Parse(await nobody.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());
        Assert.Contains("| `401` \"Sign in as a person to use this.\" |", readme);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.As().GetAsync("/vetoable")).StatusCode);

        var noHeader = await shop.As("priya", csrf: false).PostAsJsonAsync("/vetoable/changesets", NewPrice);
        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        Assert.Equal("csrf-header-missing", JsonDocument.Parse(await noHeader.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        Assert.Contains("| `403` `csrf-header-missing` |", readme);

        var id = JsonDocument.Parse(await (await shop.As("priya").PostAsJsonAsync("/vetoable/changesets", NewPrice)).Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        await shop.As("marcus").PostAsync($"/vetoable/changesets/{id}/approve", null);
        await shop.As("nora").PostAsync($"/vetoable/changesets/{id}/approve", null);

        var priya = await shop.As("priya").PostAsync($"/vetoable/changesets/{id}/revert", null);
        Assert.Equal(HttpStatusCode.Forbidden, priya.StatusCode);
        Assert.Contains("may not take back", JsonDocument.Parse(await priya.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());

        var malformed = shop.As("nora");
        malformed.DefaultRequestHeaders.TryAddWithoutValidation("If-Match", "v4"); // no quotes
        var bad = await malformed.PostAsync($"/vetoable/changesets/{id}/revert", null);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("If-Match must be \"v{version}\" (the ETag you got) or *.", JsonDocument.Parse(await bad.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString());
        Assert.Contains("| `400` \"If-Match must be \"v{version}\" (the ETag you got) or *.\" |", readme);

        Assert.Equal(HttpStatusCode.OK, (await shop.As("nora").PostAsync($"/vetoable/changesets/{id}/revert", null)).StatusCode); // optional: unconditional without it
        Assert.DoesNotContain("Take back needs `If-Match", Read("llms.txt"));
    }

    /// <summary>
    /// A new webapi has no sign-in at all (before "No sign-in yet?"). The console and the API say so with a 401; a missing
    /// sign-in is never a 500 (the page used to answer "Unable to find the required 'IAuthenticationService'").
    /// </summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Without_any_sign_in_the_console_and_the_API_answer_401_not_500(string environment)
    {
        await using var shop = await StartReadmeApp(environment, signIn: "none");
        var page = await shop.As().GetAsync("/vetoable");
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        var body = await page.Content.ReadAsStringAsync();
        Assert.Contains("Sign in to open this.", body);
        Assert.Contains("This app has no sign-in", body);
        Assert.Equal(VetoableConsole.ContentSecurityPolicy, page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.As().GetAsync("/vetoable/meta")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.As("marcus").PostAsJsonAsync("/vetoable/changesets", NewPrice)).StatusCode);
    }

    /// <summary>
    /// An app with schemes of its own but none named as the default has a sign-in; the page must not say it has none
    /// (ADR 0016 §20). It says which line is missing, and still answers 401, never 500.
    /// </summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task With_schemes_but_no_default_the_console_says_the_app_does_not_name_one(string environment)
    {
        await using var shop = await StartReadmeApp(environment, signIn: "unnamed");
        var page = await shop.As().GetAsync("/vetoable");
        Assert.Equal(HttpStatusCode.Unauthorized, page.StatusCode);
        var body = System.Net.WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("Sign in to open this.", body);
        Assert.Contains("This app has a sign-in, but it does not say which one", body);
        Assert.Contains("DefaultChallengeScheme", body);
        Assert.DoesNotContain("This app has no sign-in", body);
        Assert.DoesNotContain("no authentication scheme is registered", body);
    }
}
