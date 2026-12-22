using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Vetoable.AspNetCore;

namespace Examples.Tests;

/// <summary>
/// docs/reference/windows.md, the part a server can prove: the routes of the bundle and their headers, the script tag, the
/// console's page, and that every tag, event, token, method and component the page names exists where the page says. What a
/// window does in a browser is proved by the tests of web/packages (run when web/ or the bundle changes) and by the browser
/// tests of tests/Vetoable.E2E.Tests, not here.
/// </summary>
public class WindowsPageTests
{
    private const string Page = "docs/reference/windows.md";
    private static readonly string Text = DocScript.Read(Page);

    public sealed class Nothing { public int Id { get; set; } }

    public sealed class NothingContext(DbContextOptions<NothingContext> options) : DbContext(options)
    {
        public DbSet<Nothing> Nothings => Set<Nothing>();
    }

    private static void MapWithoutTheConsole(WebApplication app)
    {
        // snippet: ui
        app.MapVetoable();     // the API and the event stream
        app.MapVetoableUi();   // /vetoable/ui/* - the windows' bundle, the same version as the API
        // end snippet
    }

    private static void MapTheConsoles(WebApplication app)
    {
        // snippet: console
        app.MapVetoable();
        app.MapVetoableConsole();                       // → /vetoable: Inbox, Assistant, History, Admin
        app.MapVetoableConsole("/admin/approvals", o =>
        {
            o.Authorization = "Approvers";              // a policy name (or o.AuthorizeWith = http => …)
            o.Title = "Northwind approvals";            // the heading and the tab's title
            o.AppPath = "/";                            // "Back to the app"
            o.ReadOnly = false;                         // true for auditors: no write buttons (a view; rights decide)
            o.Stylesheets.Add("/css/site.css");         // your look; otherwise the system font, light
        });
        // end snippet
    }

    // PageApp maps the API itself; the page's two lines are compiled above and the second is what is run here.
    private static Task<PageApp<NothingContext>> Ui() => PageApp<NothingContext>.StartAsync(null, map: app => app.MapVetoableUi());

    /// <summary>The table of the two paths, with the cache each row shows, and the bullets under it.</summary>
    [Fact]
    public async Task The_bundle_is_served_at_the_two_paths_of_the_page_with_the_headers_the_page_lists()
    {
        await using var app = await Ui();
        var http = app.As(null); // "The bundle is public": nobody is signed in

        var rows = Regex.Matches(Text, @"^\| `GET (?<path>/vetoable/ui/[^`]+)` \| [^|]+ \| `(?<cache>[^`]+)`", RegexOptions.Multiline);
        Assert.Equal(2, rows.Count);
        byte[]? bytes = null;
        foreach (Match row in rows)
        {
            using var answer = await http.GetAsync(row.Groups["path"].Value.Replace("{hash}", VetoableUi.Hash));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Equal(row.Groups["cache"].Value.Replace(" ", ""), answer.Headers.CacheControl!.ToString().Replace(" ", ""));
            // "Every answer carries ETag, Content-Type: text/javascript; charset=utf-8, X-Content-Type-Options: nosniff and Access-Control-Allow-Origin: *"
            Assert.NotNull(answer.Headers.ETag);
            Assert.Equal("text/javascript; charset=utf-8", answer.Content.Headers.ContentType!.ToString());
            Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("*", answer.Headers.GetValues("Access-Control-Allow-Origin").Single());
            var body = await answer.Content.ReadAsByteArrayAsync();
            Assert.True(bytes is null || bytes.AsSpan().SequenceEqual(body), "the two paths answer different bytes"); // "the same bytes"
            bytes = body;

            // "If-None-Match gets 304"
            using var again = new HttpRequestMessage(HttpMethod.Get, answer.RequestMessage!.RequestUri);
            again.Headers.IfNoneMatch.Add(answer.Headers.ETag!);
            Assert.Equal(HttpStatusCode.NotModified, (await http.SendAsync(again)).StatusCode);
        }
        Assert.Contains("{hash}/vetoable-elements.js", rows[0].Groups["path"].Value);

        // "{hash} is the first 16 hex digits of the bundle's SHA-256"
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes!))[..16], VetoableUi.Hash);
        // "Any other path under /vetoable/ui/ is 404."
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/vetoable/ui/other.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/vetoable/ui/0000000000000000/vetoable-elements.js")).StatusCode);
    }

    /// <summary>"renders, with the path and the hash of this version": the tag of the page's html block, with this version's values.</summary>
    [Fact]
    public async Task The_script_tag_is_the_one_the_page_shows_and_its_integrity_is_the_bundles()
    {
        var shown = Regex.Match(Text, "```html\n(?<tag><script type=\"module\".*?</script>)\n```", RegexOptions.Singleline);
        Assert.True(shown.Success, "the page no longer shows the rendered script tag");
        string OneLine(string s) => Regex.Replace(s, @"\s+", " ");
        var pattern = Regex.Escape(OneLine(shown.Groups["tag"].Value)).Replace("1f2e3d4c5b6a7980", "[0-9a-f]{16}").Replace("sha384-…", "sha384-[A-Za-z0-9+/=]+");
        Assert.Matches($"^{pattern}$", OneLine(VetoableUi.ScriptTag()));
        Assert.Contains("VetoableUi.ScriptTag()", Text);

        await using var app = await Ui();
        var bytes = await app.As(null).GetByteArrayAsync(VetoableUi.Path); // "VetoableUi.Path and VetoableUi.Integrity give the two values"
        Assert.Equal("sha384-" + Convert.ToBase64String(SHA384.HashData(bytes)), VetoableUi.Integrity);
        Assert.Contains($"src=\"{VetoableUi.Path}\"", VetoableUi.ScriptTag());
        Assert.Contains($"integrity=\"{VetoableUi.Integrity}\"", VetoableUi.ScriptTag());
    }

    /// <summary>Every tag, event and CSS token the page names is in the bundle a host serves: a renamed or removed one fails here.</summary>
    [Fact]
    public async Task Every_tag_event_and_token_the_page_names_is_in_the_served_bundle()
    {
        await using var app = await Ui();
        var bundle = await app.As(null).GetStringAsync(VetoableUi.Path);

        var tags = Regex.Matches(Text, @"<(?<tag>vetoable-[a-z-]+)").Select(m => m.Groups["tag"].Value).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.True(tags.Count >= 14, string.Join(", ", tags));
        foreach (var tag in tags) Assert.True(Regex.IsMatch(bundle, $"[\"'`]{tag}[\"'`]"), $"the page names <{tag}>, which the bundle does not define");

        // The events table is exactly the events the windows raise: one the windows dropped, or a new one, fails here.
        var events = Regex.Matches(Text, @"^\| `(?<event>vetoable-[a-z-]+)` \| `\{", RegexOptions.Multiline).Select(m => m.Groups["event"].Value).Order(StringComparer.Ordinal).ToList();
        var raised = Directory.EnumerateFiles(Path.Combine(DocScript.Root, "web/packages/elements/src"), "*.ts", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\bemit\(\s*'(?<event>vetoable-[a-z-]+)'").Select(m => m.Groups["event"].Value)).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(raised, events);
        foreach (var e in events) Assert.True(Regex.IsMatch(bundle, $"[\"'`]{e}[\"'`]"), $"the page names the event {e}, which the bundle never raises");

        var tokens = Regex.Matches(Text, @"`(?<token>--vt-[a-z-]+)`").Select(m => m.Groups["token"].Value).Distinct().ToList();
        Assert.True(tokens.Count >= 25, string.Join(", ", tokens));
        foreach (var token in tokens) Assert.True(bundle.Contains(token, StringComparison.Ordinal), $"the page names the token {token}, which the bundle does not read");
    }

    /// <summary>The methods, options and components the page names exist with those names: the page cannot keep a name that was renamed.</summary>
    [Fact]
    public void Every_method_option_and_component_the_page_names_exists()
    {
        var methods = typeof(VetoableUi).Assembly.GetExportedTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).Select(m => m.Name).ToHashSet();
        var named = Regex.Matches(Text, @"\b(?<name>MapVetoable\w*)\b").Select(m => m.Groups["name"].Value).Distinct().ToList();
        Assert.True(named.Count >= 12, string.Join(", ", named));
        foreach (var name in named) Assert.Contains(name, methods);

        // The console's options, as the snippet sets them (it compiles above) and as the bullets name them.
        var options = typeof(VetoableConsoleOptions).GetProperties().Select(p => p.Name).ToHashSet();
        foreach (var option in new[] { "Authorization", "AuthorizeWith", "AllowAnonymous", "ReadOnly", "Title", "AppPath", "Stylesheets" })
        {
            Assert.Contains($"`{option}", Text.Replace("o.", "`"));
            Assert.Contains(option, options);
        }

        // Blazor: each component of the page's razor block, and each parameter it sets, is in the pinned public surface of Vetoable.Blazor.
        var surface = DocScript.Read("tests/PublicSurface/Vetoable.Blazor.txt");
        var razor = Regex.Match(Text, "```razor\n(?<code>.*?)```", RegexOptions.Singleline).Groups["code"].Value;
        var components = Regex.Matches(razor, @"<(?<name>Vetoable\w+)(?<attributes>[^>]*)>");
        Assert.Equal(4, components.Count);
        foreach (Match component in components)
        {
            Assert.Contains($"class Vetoable.Blazor.{component.Groups["name"].Value} ", surface);
            foreach (Match attribute in Regex.Matches(component.Groups["attributes"].Value, @"(?<name>\w+)="))
                Assert.Matches($@" {attribute.Groups["name"].Value} \{{ get; set; \}}", surface);
        }
        foreach (Match other in Regex.Matches(Text, @"`<(?<name>Vetoable[A-Z]\w+)[ />]"))
            if (!Text.Contains($"`@vetoable/react` has `<{other.Groups["name"].Value}>`", StringComparison.Ordinal)) Assert.Contains($"class Vetoable.Blazor.{other.Groups["name"].Value} ", surface);

        // React: each component of the page's tsx block is exported by @vetoable/react, with the props the block uses.
        var react = DocScript.Read("web/packages/react/src/index.ts") + DocScript.Read("web/packages/react/src/wrap.ts");
        var tsx = Regex.Match(Text, "```tsx\n(?<code>.*?)```", RegexOptions.Singleline).Groups["code"].Value;
        var imported = Regex.Match(tsx, @"import \{ (?<names>[^}]+) \} from '@vetoable/react';").Groups["names"].Value.Split(", ");
        Assert.Equal(3, imported.Length);
        foreach (var name in imported) Assert.Matches($@"export (const|function) {name}\b", react);
        foreach (Match prop in Regex.Matches(tsx, @"\s(?<name>[a-zA-Z]+)=\{"))
            Assert.Matches($@"\b{prop.Groups["name"].Value}\??:", react);
        Assert.Matches(@"export (const|function) VetoableBell\b", react);
    }

    /// <summary>The console's bullets "Who may open it" and "Strict", on the page MapVetoableConsole() serves.</summary>
    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]      // "only for a developer on their own machine"
    [InlineData("Production", HttpStatusCode.Forbidden)] // "shows everyone else a 403 page saying how to configure it"
    public async Task The_console_opens_for_a_developer_on_their_own_machine_and_is_one_strict_page(string environment, HttpStatusCode expected)
    {
        await using var app = await PageApp<NothingContext>.StartAsync(null, map: a => a.MapVetoableConsole(), environment: environment,
            settings: new(), staffPolicy: false); // nothing configured: no approvers, no vetoable:staff policy
        using var answer = await app.As(null).GetAsync("/vetoable");
        Assert.Equal(expected, answer.StatusCode);
        var page = await answer.Content.ReadAsStringAsync();
        if (expected != HttpStatusCode.OK) { Assert.Contains("MapVetoableConsole", page); return; } // it says how to configure it

        // "One static page: no inline script or style, the bundle by its integrity, Content-Security-Policy: default-src 'self', ... never cached."
        Assert.StartsWith("default-src 'self'", answer.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(answer.Headers.CacheControl!.NoStore || answer.Headers.CacheControl.NoCache, answer.Headers.CacheControl.ToString());
        Assert.Contains($"integrity=\"{VetoableUi.Integrity}\"", page);
        Assert.Contains("<vetoable-console", page);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)[^>]*>\s*\S", page); // no inline script
        Assert.DoesNotContain("<style", page);
        Assert.DoesNotMatch(@"\sstyle=", page);
    }

    /// <summary>The second console of the page's snippet: its title, its stylesheet and its link back, for a person its policy lets in.</summary>
    [Fact]
    public async Task The_configured_console_of_the_snippet_has_its_title_its_stylesheet_and_its_way_back()
    {
        await using var app = await PageApp<NothingContext>.StartAsync(null, map: MapTheConsoles,
            services: s => Microsoft.Extensions.DependencyInjection.PolicyServiceCollectionExtensions.AddAuthorization(s, o => o.AddPolicy("Approvers", p => p.RequireRole("staff"))));
        Assert.Equal(HttpStatusCode.OK, (await app.As("marcus").GetAsync("/vetoable")).StatusCode);

        using var answer = await app.As("marcus").GetAsync("/admin/approvals");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var page = await answer.Content.ReadAsStringAsync();
        Assert.Contains("<title>Northwind approvals</title>", page);
        Assert.Contains("href=\"/css/site.css\"", page);
        Assert.Contains("app-path=\"/\"", page);

        // "o.Authorization: a policy name": without a sign-in the page is not served.
        Assert.NotEqual(HttpStatusCode.OK, (await app.As(null).GetAsync("/admin/approvals")).StatusCode);
    }
}
