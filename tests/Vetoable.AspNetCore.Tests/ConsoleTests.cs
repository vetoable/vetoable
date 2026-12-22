using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>
/// ADR 0016 §20: MapVetoableConsole serves one strict page built from the windows; local requests only until the host says
/// who may open it; the staff policy or the host's own; read-only is the page's view, rights decide.
/// </summary>
public class ConsoleTests
{
    /// <summary>The environment the console sees (a test cannot change the builder's after it is created).</summary>
    private sealed class Env(string name, Microsoft.Extensions.Hosting.IHostEnvironment real) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = real.ApplicationName;
        public string ContentRootPath { get; set; } = real.ContentRootPath;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = real.ContentRootFileProvider;
    }

    /// <summary>A request from elsewhere: the test sets the remote address with X-Test-Remote.</summary>
    private sealed class RemoteFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, go) =>
            {
                if (http.Request.Headers.TryGetValue("X-Test-Remote", out var ip)) http.Connection.RemoteIpAddress = IPAddress.Parse(ip!);
                await go(http);
            });
            next(app);
        };
    }

    private static WebShop Shop(Action<VetoableConsoleOptions>? options = null, string path = "/vetoable", bool staffPolicy = false,
        Action<AuthorizationOptions>? policies = null, string environment = "Development") =>
        new(b =>
        {
            b.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new Env(environment, b.Environment));
            b.Services.AddTransient<IStartupFilter, RemoteFromHeader>();
            if (staffPolicy) b.Services.AddAuthorization(o => o.AddPolicy(VetoablePolicies.Staff, p => p.RequireRole("staff")));
            if (policies is not null) b.Services.AddAuthorization(policies);
        }, map: app => app.MapVetoableConsole(path, options));

    private static async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Answer)> Get(HttpClient http, string path, string? remote = null,
        params (string Name, string Value)[] headers)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, path);
        if (remote is not null) ask.Headers.Add("X-Test-Remote", remote);
        foreach (var (n, v) in headers) ask.Headers.TryAddWithoutValidation(n, v);
        var answer = await http.SendAsync(ask);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync(), answer);
    }

    [Fact]
    public async Task One_strict_page_from_the_windows_with_the_bundle_by_its_integrity()
    {
        await using var shop = Shop();
        var (status, body, answer) = await Get(shop.Http(null), "/vetoable");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("text/html; charset=utf-8", answer.Content.Headers.ContentType!.ToString());
        Assert.Equal(VetoableConsole.ContentSecurityPolicy, answer.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("script-src 'self'", VetoableConsole.ContentSecurityPolicy);
        Assert.DoesNotContain("unsafe", VetoableConsole.ContentSecurityPolicy);
        Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", answer.Headers.CacheControl!.ToString());
        Assert.Contains("<vetoable-console page heading=\"Vetoable\" base-url=\"/vetoable\"></vetoable-console>", body);
        Assert.Contains($"integrity=\"{VetoableUi.Integrity}\"", body);
        Assert.Contains($"src=\"{VetoableUi.Path}\"", body);
        Assert.DoesNotContain("<script>", body); // no inline script
        Assert.DoesNotContain("style=", body);   // no inline style
        Assert.Equal(HttpStatusCode.OK, (await shop.Http(null).GetAsync(VetoableUi.Path)).StatusCode); // it mapped the bundle
        Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(null), "/vetoable/")).Status); // a trailing slash too
    }

    [Fact]
    public async Task Unconfigured_it_opens_only_for_a_developer_on_this_machine_never_behind_a_proxy_or_in_production()
    {
        await using (var dev = Shop())
        {
            Assert.Equal(HttpStatusCode.OK, (await Get(dev.Http(null), "/vetoable", "127.0.0.1")).Status); // Development, http://localhost
            // A same-host reverse proxy, sidecar or tunnel: loopback too, but it forwards, or names another host.
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(dev.Http(null), "/vetoable", "127.0.0.1", ("X-Forwarded-For", "203.0.113.7"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(dev.Http(null), "/vetoable", "127.0.0.1", ("Forwarded", "for=203.0.113.7"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(dev.Http(null), "/vetoable", "127.0.0.1", ("X-Real-IP", "203.0.113.7"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(dev.Http(null), "/vetoable", "127.0.0.1", ("Host", "example.com"))).Status);
        }
        await using (var prod = Shop(environment: "Production"))
        {
            var (status, body, _) = await Get(prod.Http(null), "/vetoable", "127.0.0.1");
            Assert.Equal(HttpStatusCode.Forbidden, status);
            Assert.Contains("Configure who can open /vetoable.", body);
        }
    }

    [Fact]
    public async Task AllowAnonymous_is_warned_once_at_startup_it_opens_the_page_not_the_data()
    {
        await using var shop = Shop(o => o.AllowAnonymous = true, environment: "Production");
        var health = shop.Services.GetRequiredService<Vetoable.VetoableHealth>();
        Assert.Contains(VetoableConsole.AnonymousWarning("/vetoable"), health.Warnings);
        Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(null), "/vetoable", "203.0.113.7")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.Http(null).GetAsync("/vetoable/changesets")).StatusCode); // not the data
    }

    [Fact]
    public async Task Until_configured_it_opens_only_from_this_machine_and_says_how_to_configure_it()
    {
        await using var shop = Shop();
        Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(null), "/vetoable", "127.0.0.1")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(null), "/vetoable", "::1")).Status);
        var (status, body, answer) = await Get(shop.Http(null), "/vetoable", "203.0.113.7");
        Assert.Contains("a developer on this machine", body);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("Configure who can open /vetoable.", body);
        Assert.Contains("docs/reference/windows.md", body);
        Assert.DoesNotContain("vetoable-console", body);
        Assert.Equal(VetoableConsole.ContentSecurityPolicy, answer.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task With_the_staff_policy_a_signed_in_staff_member_from_anywhere_others_a_403_page_anonymous_a_challenge()
    {
        await using var shop = Shop(staffPolicy: true);
        shop.Users.Roles["priya"].Add("staff");
        shop.Users.Roles["sam"] = ["support"];
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(shop.Http(null), "/vetoable", "203.0.113.7")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(shop.Http(null), "/vetoable")).Status); // not even local, once configured
        var (status, body, _) = await Get(shop.Http(shop.Token("sam")), "/vetoable", "203.0.113.7");
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("This is only available to staff.", body);
        Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(shop.Token("priya")), "/vetoable", "203.0.113.7")).Status);
    }

    [Fact]
    public async Task The_hosts_own_policy_or_rule_decides()
    {
        await using (var shop = Shop(o => o.Authorization = "Approvers", policies: o => o.AddPolicy("Approvers", p => p.RequireRole("manager"))))
        {
            Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(shop.Token("priya")), "/vetoable", "203.0.113.7")).Status); // priya: manager
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(shop.Http(shop.Token("sam")), "/vetoable", "203.0.113.7")).Status);
        }
        await using (var shop = Shop(o => o.AuthorizeWith = http => http.Request.Headers.ContainsKey("X-Open")))
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, "/vetoable");
            ask.Headers.Add("X-Open", "1");
            ask.Headers.Add("X-Test-Remote", "203.0.113.7");
            Assert.Equal(HttpStatusCode.OK, (await shop.Http(null).SendAsync(ask)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(shop.Http(null), "/vetoable", "203.0.113.7")).Status);
        }
        await using (var shop = Shop(o => o.AllowAnonymous = true))
            Assert.Equal(HttpStatusCode.OK, (await Get(shop.Http(null), "/vetoable", "203.0.113.7")).Status); // the host's explicit choice
    }

    [Fact]
    public async Task Read_only_marks_the_page_and_changes_no_rights()
    {
        await using var shop = Shop(o => o.ReadOnly = true);
        Assert.Contains(" read-only></vetoable-console>", (await Get(shop.Http(null), "/vetoable")).Body);
        // A view, not a permission: the API decides by the person's rights, as it always does.
        Assert.NotEqual(HttpStatusCode.Forbidden, (await shop.Http(shop.Token("priya")).PostAsync($"/vetoable/changesets/{Guid.NewGuid()}/approve", null)).StatusCode);
    }

    [Fact]
    public async Task Path_title_back_link_stylesheets_and_scheme_come_from_the_options_encoded()
    {
        await using var shop = Shop(o =>
        {
            o.Title = "Northwind <approvals>";
            o.AppPath = "/?a=1&b=2";
            o.Stylesheets.Add("/css/site.css");
            o.ColorScheme = "light dark";
        }, path: "/admin/approvals");
        var (status, body, _) = await Get(shop.Http(null), "/admin/approvals");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("<title>Northwind &lt;approvals&gt;</title>", body);
        Assert.Contains("heading=\"Northwind &lt;approvals&gt;\"", body);
        Assert.Contains("app-path=\"/?a=1&amp;b=2\"", body);
        Assert.Contains("<link rel=\"stylesheet\" href=\"/css/site.css\">", body);
        Assert.Contains("<meta name=\"color-scheme\" content=\"light dark\">", body);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(shop.Http(null), "/vetoable")).Status);
    }

    [Fact]
    public async Task A_host_that_mapped_the_bundle_already_is_fine()
    {
        await using var shop = new WebShop(b => b.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(new Env("Development", b.Environment)), map: app =>
        {
            app.MapVetoableUi();
            app.MapVetoableConsole();
        });
        Assert.Equal(HttpStatusCode.OK, (await shop.Http(null).GetAsync(VetoableUi.Path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await shop.Http(null).GetAsync("/vetoable")).StatusCode);
    }
}
