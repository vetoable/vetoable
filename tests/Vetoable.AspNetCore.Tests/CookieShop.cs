using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Vetoable.AspNetCore.Tests;

/// <summary>The app's session cookie "shop-user": what a browser sends on its own, to any request to the site.</summary>
public sealed class ShopCookie(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e)
    : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
{
    public const string Name = "shop-user";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(Request.Cookies[Name] is { Length: > 0 } user
            ? AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", user), new Claim("sid", "session")], "cookie", "sub", "role")), "cookie"))
            : AuthenticateResult.NoResult());
}

/// <summary>The shop with its session cookie next to Bearer tokens: Bearer when the request has one, else the cookie.</summary>
public static class CookieShop
{
    public static WebShop Create() => new(b =>
    {
        b.Services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, ShopCookie>("cookie", null)
            .AddPolicyScheme("bearer-or-cookie", null, o => o.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal) ? JwtBearerDefaults.AuthenticationScheme : "cookie");
        b.Services.Configure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = "bearer-or-cookie");
    });

    /// <summary>A browser signed in as <paramref name="user"/>: the cookie goes with every request, headers only when code adds them.</summary>
    public static HttpClient Browser(this WebShop shop, string user)
    {
        var http = shop.App.GetTestServer().CreateClient();
        http.DefaultRequestHeaders.Add("Cookie", $"{ShopCookie.Name}={user}");
        return http;
    }

    public static async Task<(int Status, JsonElement Body, string? ETag)> Send(this HttpClient http, HttpMethod method, string path,
        object? body = null, bool csrf = true, string? ifMatch = null)
    {
        using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (csrf) req.Headers.Add("X-Vetoable-Request", "1"); // the wire contract, spelled out
        if (ifMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var res = await http.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        return ((int)res.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default, res.Headers.ETag?.ToString());
    }
}
