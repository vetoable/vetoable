namespace Vetoable.Sandbox;

/// <summary>
/// Headers for a public page (review 3.1): a CSP that fits the SPA (own scripts and fonts only; inline style attributes are
/// used by React for small things like a size), no framing, no sniffing, no referrer. index.html is always revalidated;
/// the hashed files under /assets never change, so they are cached for a year.
/// </summary>
public sealed class SecurityHeaders(RequestDelegate next)
{
    public const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; " +
        "connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    public Task InvokeAsync(HttpContext http)
    {
        http.Response.OnStarting(() =>
        {
            var h = http.Response.Headers;
            h.ContentSecurityPolicy = Csp;
            h.XContentTypeOptions = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            h.XFrameOptions = "DENY";
            h.Remove("Server");
            var path = http.Request.Path;
            // API answers are never cached, errors included: a 410 cached by the browser would break the sandbox for good (QA B1).
            if (path.StartsWithSegments("/sandbox") || path.StartsWithSegments("/vetoable")) h.CacheControl = "no-store";
            else if (path.StartsWithSegments("/assets")) h.CacheControl = "public, max-age=31536000, immutable";
            else if (!path.StartsWithSegments("/sandbox") && !path.StartsWithSegments("/vetoable") && http.Response.ContentType?.StartsWith("text/html") == true)
                h.CacheControl = "no-cache";
            return Task.CompletedTask;
        });
        return next(http);
    }
}
