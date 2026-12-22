using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.AspNetCore.Tests;

/// <summary>ADR 0016 §17: MapVetoableUi serves the windows' bundle shipped inside this package.</summary>
public class UiTests
{
    private static async Task<(WebApplication App, HttpClient Http)> Host(Action<WebApplication> map, Action<WebApplicationBuilder>? build = null)
    {
        var b = WebApplication.CreateBuilder();
        b.WebHost.UseTestServer();
        build?.Invoke(b);
        var app = b.Build();
        map(app);
        await app.StartAsync();
        return (app, app.GetTestClient());
    }

    /// <summary>The committed bundle (web/ builds it into src/Vetoable.AspNetCore/ui, a web test keeps it in step).</summary>
    private static byte[] Committed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vetoable.slnx"))) dir = dir.Parent;
        return File.ReadAllBytes(Path.Combine(dir!.FullName, "src", "Vetoable.AspNetCore", "ui", VetoableUi.FileName));
    }

    [Fact]
    public async Task The_hashed_path_is_the_committed_bundle_immutable_with_its_ETag_and_nosniff()
    {
        var (app, http) = await Host(a => a.MapVetoableUi());
        await using var _ = app;
        var answer = await http.GetAsync(VetoableUi.Path);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("text/javascript; charset=utf-8", answer.Content.Headers.ContentType!.ToString());
        Assert.Equal("public, max-age=31536000, immutable", answer.Headers.CacheControl!.ToString());
        Assert.Equal($"\"{VetoableUi.Hash}\"", answer.Headers.ETag!.Tag);
        Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("*", answer.Headers.GetValues("Access-Control-Allow-Origin").Single()); // crossorigin + integrity from anywhere
        var bytes = await answer.Content.ReadAsByteArrayAsync();
        Assert.Equal(Committed(), bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes))[..16], VetoableUi.Hash);
        Assert.Equal("sha384-" + Convert.ToBase64String(SHA384.HashData(bytes)), VetoableUi.Integrity);
        Assert.Equal($"/vetoable/ui/{VetoableUi.Hash}/vetoable-elements.js", VetoableUi.Path);
    }

    [Fact]
    public async Task The_plain_path_revalidates_and_an_unchanged_bundle_is_a_304()
    {
        var (app, http) = await Host(a => a.MapVetoableUi());
        await using var _ = app;
        var answer = await http.GetAsync("/vetoable/ui/vetoable-elements.js");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("no-cache", answer.Headers.CacheControl!.ToString());
        Assert.Equal("*", answer.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal(Committed(), await answer.Content.ReadAsByteArrayAsync());
        foreach (var path in new[] { "/vetoable/ui/vetoable-elements.js", VetoableUi.Path })
        {
            using var again = new HttpRequestMessage(HttpMethod.Get, path);
            again.Headers.TryAddWithoutValidation("If-None-Match", answer.Headers.ETag!.Tag);
            var notModified = await http.SendAsync(again);
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Empty(await notModified.Content.ReadAsByteArrayAsync());
            Assert.Equal(answer.Headers.ETag.Tag, notModified.Headers.ETag!.Tag);
            Assert.Equal("*", notModified.Headers.GetValues("Access-Control-Allow-Origin").Single());
        }
        using var other = new HttpRequestMessage(HttpMethod.Get, "/vetoable/ui/vetoable-elements.js");
        other.Headers.TryAddWithoutValidation("If-None-Match", "\"0000000000000000\"");
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(other)).StatusCode);
    }

    [Fact]
    public async Task Another_version_or_another_file_is_a_404()
    {
        var (app, http) = await Host(a => a.MapVetoableUi());
        await using var _ = app;
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/vetoable/ui/0123456789abcdef/vetoable-elements.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/vetoable/ui/other.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/vetoable/ui/{VetoableUi.Hash}/other.js")).StatusCode);
    }

    [Fact]
    public async Task The_bundle_is_public_even_when_the_host_requires_sign_in_everywhere()
    {
        var (app, http) = await Host(
            a => { a.UseAuthorization(); a.MapGet("/private", () => "secret"); a.MapVetoableUi(); },
            b =>
            {
                b.Services.AddAuthentication("cookie").AddCookie("cookie");
                b.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            });
        await using var _ = app;
        Assert.NotEqual(HttpStatusCode.OK, (await http.GetAsync("/private")).StatusCode); // the policy bites
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(VetoableUi.Path)).StatusCode);
    }

    [Fact]
    public async Task It_is_a_line_of_its_own_and_not_part_of_the_API_document()
    {
        var (app, http) = await Host(a => { a.MapOpenApi(); a.MapVetoableUi(); }, b => b.Services.AddOpenApi());
        await using var _ = app;
        var document = await http.GetStringAsync("/openapi/v1.json");
        Assert.DoesNotContain("/vetoable/ui", document);
        await using var shop = new WebShop(); // MapVetoable(): the API, not the windows
        Assert.Equal(404, (await shop.Http(shop.Token("priya")).Send(HttpMethod.Get, VetoableUi.Path)).Status);
    }

    [Fact]
    public void The_script_tag_is_one_module_file_with_its_integrity_never_an_inline_script()
    {
        var tag = VetoableUi.ScriptTag();
        Assert.Equal($"<script type=\"module\" src=\"{VetoableUi.Path}\" integrity=\"{VetoableUi.Integrity}\" crossorigin=\"anonymous\"></script>", tag);
        Assert.EndsWith("\"></script>", tag); // nothing between the tags
        Assert.Contains("src=\"/app/ui/", VetoableUi.ScriptTag("/ui", pathBase: "/app/"));
        Assert.Contains("/elsewhere/" + VetoableUi.Hash + "/vetoable-elements.js", VetoableUi.ScriptTag("/elsewhere/"));
    }
}
