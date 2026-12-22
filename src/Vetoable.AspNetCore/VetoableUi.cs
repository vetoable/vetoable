using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Vetoable.AspNetCore;

/// <summary>
/// The windows' bundle (<c>@vetoable/elements</c>, one ES module) served from inside this package, so a .NET host needs no
/// npm and always gets the windows of its API's version (ADR 0016 §17, docs/reference/windows.md). The bundle is public: it
/// holds no data and no secret, and every window reads its data through the API as the person.
/// </summary>
public static class VetoableUi
{
    public const string DefaultPrefix = "/vetoable/ui";
    public const string FileName = "vetoable-elements.js";
    private const string ResourceName = "Vetoable.AspNetCore.ui.vetoable-elements.js";
    private const string ContentType = "text/javascript; charset=utf-8";

    private sealed record Bundle(byte[] Bytes, string Hash, string ETag, string Integrity);

    private static readonly Lazy<Bundle> Current = new(() =>
    {
        using var stream = typeof(VetoableUi).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"The windows' bundle {ResourceName} is missing from Vetoable.AspNetCore.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
        return new Bundle(bytes, hash, $"\"{hash}\"", "sha384-" + Convert.ToBase64String(SHA384.HashData(bytes)));
    });

    /// <summary>The first 16 hex digits of the bundle's SHA-256: the version in the immutable path.</summary>
    public static string Hash => Current.Value.Hash;

    /// <summary>The bundle's Subresource Integrity value, for the script tag's <c>integrity</c>.</summary>
    public static string Integrity => Current.Value.Integrity;

    /// <summary>The bundle's immutable path under the default prefix.</summary>
    public static string Path => PathUnder(DefaultPrefix);

    /// <summary>The bundle's immutable path under a prefix (and the host's path base, when it has one).</summary>
    public static string PathUnder(string prefix) => $"{prefix.TrimEnd('/')}/{Hash}/{FileName}";

    /// <summary>
    /// The one tag a page needs: <c>&lt;script type="module" src="…" integrity="sha384-…" crossorigin="anonymous"&gt;</c>. A
    /// file, never an inline script, so a strict Content-Security-Policy (<c>script-src 'self'</c>) allows it.
    /// </summary>
    public static string ScriptTag(string prefix = DefaultPrefix, string pathBase = "")
    {
        var src = HtmlEncoder.Default.Encode(pathBase.TrimEnd('/') + PathUnder(prefix));
        return $"<script type=\"module\" src=\"{src}\" integrity=\"{Integrity}\" crossorigin=\"anonymous\"></script>";
    }

    /// <summary>
    /// Serves the windows: <c>{prefix}/{hash}/vetoable-elements.js</c> (immutable, a year) and <c>{prefix}/vetoable-elements.js</c>
    /// (revalidated by ETag). Not part of <c>MapVetoable()</c> and not in the API's document: it serves a file. Open to anyone,
    /// even under a fallback policy that requires sign-in (a sign-in page may show a window).
    /// </summary>
    public static RouteGroupBuilder MapVetoableUi(this IEndpointRouteBuilder app, string prefix = DefaultPrefix)
    {
        var group = app.MapGroup(prefix);
        group.MapGet("/{hash}/" + FileName, (HttpContext http, string hash) =>
            string.Equals(hash, Hash, StringComparison.Ordinal) ? Serve(http, immutable: true) : Results.NotFound());
        group.MapGet("/" + FileName, (HttpContext http) => Serve(http, immutable: false));
        group.AllowAnonymous();
        group.ExcludeFromDescription();
        return group;
    }

    private static IResult Serve(HttpContext http, bool immutable)
    {
        var bundle = Current.Value;
        var headers = http.Response.Headers;
        headers.ETag = bundle.ETag;
        headers.CacheControl = immutable ? "public, max-age=31536000, immutable" : "no-cache";
        headers.XContentTypeOptions = "nosniff";
        // A public file: a page on another origin may load it with crossorigin="anonymous" and its integrity (SRI needs CORS).
        headers.AccessControlAllowOrigin = "*";
        var asked = http.Request.Headers.IfNoneMatch;
        if (asked.Count > 0 && EntityTagHeaderValue.TryParseList(asked, out var tags) &&
            tags.Any(t => t.Equals(EntityTagHeaderValue.Any) || t.Tag.Equals(bundle.ETag)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(bundle.Bytes, ContentType);
    }
}
