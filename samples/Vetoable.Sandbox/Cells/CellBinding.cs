using Vetoable.AspNetCore;
using Vetoable.Sandbox.Identity;

namespace Vetoable.Sandbox.Cells;

/// <summary>
/// Puts the visitor's cell under every /sandbox and /vetoable request: the request's services become the cell's (falling back
/// to the host's for ASP.NET's own), so the library's endpoints, mapped once, run against the visitor's own shop and store.
/// No cookie: 401. A cookie whose cell is gone: 410, and the SPA quietly asks for a new one.
/// </summary>
public sealed class CellBinding(RequestDelegate next, CellRegistry cells, SandboxSession session)
{
    /// <summary>Paths that work without a cell: making one, replacing one, the code panel.</summary>
    private static readonly string[] Open = ["/sandbox/session", "/sandbox/reset", "/sandbox/snippets"];

    public static Cell Of(HttpContext http) => http.Features.Get<Cell>() ?? throw new InvalidOperationException("No cell bound to this request.");

    public async Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path;
        if (!(path.StartsWithSegments("/sandbox") || path.StartsWithSegments("/vetoable")) || Open.Any(o => path.StartsWithSegments(o)))
        {
            await next(http);
            return;
        }
        // A cookie of one sandbox and a token of another: never data of one with the identity of the other (review E6).
        if (session.Read(http.Request) is { } byCookie && session.ReadToken(http.Request) is { } byToken && byToken.Cell != byCookie)
        {
            await Problem(http, StatusCodes.Status400BadRequest, "This request names two different sandboxes (its cookie and its token). Reload the page.");
            return;
        }
        if (session.Cell(http.Request) is not { } id)
        {
            await Problem(http, StatusCodes.Status401Unauthorized, "No sandbox session: POST /sandbox/session first.");
            return;
        }
        var found = await cells.FindAsync(id);
        if (found is not CellLookup.Found(var cell))
        {
            // Why it is gone, so the SPA says the right thing (QA M3): "restarted" is a cell this process never had.
            var reason = (found as CellLookup.Gone)?.Reason ?? "expired";
            await Results.Problem(detail: reason == "restarted"
                    ? "The sandbox restarted, so this session is gone. POST /sandbox/session for a fresh one."
                    : "This sandbox expired after an hour without use. POST /sandbox/session for a fresh one.",
                statusCode: StatusCodes.Status410Gone, extensions: new Dictionary<string, object?> { ["reason"] = reason }).ExecuteAsync(http);
            return;
        }

        // Every answer names the cell it came from: a tab showing another (older) cell sees it and re-syncs (QA F2).
        http.Response.Headers["X-Sandbox-Cell"] = cell.Id;
        var host = http.RequestServices;
        await using var scope = cell.Services.CreateAsyncScope();
        http.Features.Set(cell);
        http.RequestServices = new CellRequestServices(scope.ServiceProvider, host);
        // A stream lives until the cell ends (it hears why); every other request holds the cell open while it runs.
        using var use = path.StartsWithSegments("/sandbox/stream") ? null : cell.Use();
        try { await next(http); }
        finally
        {
            http.RequestServices = host;
            if (!HttpMethods.IsGet(http.Request.Method)) cell.Nudge(); // deliver what the request wrote now
        }
    }

    internal static Task Problem(HttpContext http, int status, string detail) =>
        Results.Problem(detail: detail, statusCode: status).ExecuteAsync(http);
}

/// <summary>
/// The cell's services first (it is the app), the host's for what the cell does not have and for ASP.NET's own types (JSON
/// options, problem details), which are configured on the host.
/// </summary>
internal sealed class CellRequestServices(IServiceProvider cell, IServiceProvider host) : IServiceProvider
{
    public object? GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider)) return this;
        if (HostOwned(serviceType)) return host.GetService(serviceType) ?? cell.GetService(serviceType);
        var mine = cell.GetService(serviceType);
        return mine is null || mine is System.Collections.IEnumerable e && serviceType.IsGenericType && !e.GetEnumerator().MoveNext()
            ? host.GetService(serviceType) ?? mine
            : mine;
    }

    private static bool HostOwned(Type t) =>
        t.Namespace?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true
        || t.IsGenericType && t.GetGenericArguments().Any(HostOwned);
}

/// <summary>
/// CSRF: a write must carry X-Sandbox-As, X-Requested-With or the library's X-Vetoable-Request. A cross-site form cannot set a
/// header, and SameSite=Strict keeps the cookie off cross-site requests too. The library's own endpoints (/vetoable) also
/// demand X-Vetoable-Request themselves, as in any host (ADR 0015 §4).
/// </summary>
public sealed class RequireCustomHeader(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path;
        var write = !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || HttpMethods.IsOptions(http.Request.Method));
        if (write && (path.StartsWithSegments("/sandbox") || path.StartsWithSegments("/vetoable"))
                  && !http.Request.Headers.ContainsKey(SandboxSignIn.Header) && !http.Request.Headers.ContainsKey("X-Requested-With")
                  && !http.Request.Headers.ContainsKey(VetoableCsrf.Header))
            return CellBinding.Problem(http, StatusCodes.Status403Forbidden, $"Send the header {VetoableCsrf.Header}: 1 with every write.");
        return next(http);
    }
}
