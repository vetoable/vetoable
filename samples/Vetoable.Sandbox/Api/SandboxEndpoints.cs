using Vetoable.Sandbox.Cells;

namespace Vetoable.Sandbox.Api;

/// <summary>The /sandbox/* API the SPA calls (see the list in SandboxEndpoints.MapSandbox).</summary>
public static class SandboxEndpoints
{
    public static RouteGroupBuilder MapSandbox(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/sandbox").AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (SandboxProblem p) { return Results.Problem(detail: p.Message, statusCode: p.Status); }
        });
        // Every read retries a moment on a SQLite table lock (the assistant's dry run writing in the same shared cache).
        g.AddEndpointFilter(async (context, next) =>
            HttpMethods.IsGet(context.HttpContext.Request.Method)
                ? await Busy.RetryAsync(async () => await next(context), context.HttpContext.RequestAborted)
                : await next(context));

        // New cells per IP are limited inside: only when a cell is really created (review 1.2).
        g.MapPost("/session", Session.OpenAsync);
        g.MapPost("/reset", Session.ResetAsync);
        g.MapGet("/state", (HttpContext http, SandboxOptions options) => State.ReadAsync(CellBinding.Of(http), http.RequestServices, options, http.RequestAborted));
        g.MapGet("/stream", Stream.RunAsync);
        g.MapGet("/snippets", Snippets.Get);

        g.MapPost("/complaints", async (HttpContext http, ComplaintRequest body, SandboxLimits limits) =>
        {
            var (id, _) = await Complaints.FileAsync(CellBinding.Of(http), body, limits, http.RequestAborted);
            return Results.Accepted("/sandbox/state", new ComplaintAccepted(id));
        }).RequireRateLimiting(Limits.ComplaintPolicy);

        g.MapPost("/chat", (HttpContext http, ChatRequest body, SandboxLimits limits, CancellationToken ct) =>
            Chat.SendAsync(CellBinding.Of(http), http.RequestServices, body, limits, ct)).RequireRateLimiting(Limits.ComplaintPolicy);

        // Try to break it (design v2 §5). Meanwhile and tamper keep the SPA client's paths.
        g.MapPost("/break/trick", (HttpContext http, SandboxLimits limits, CancellationToken ct) =>
            BreakIt.TrickAsync(CellBinding.Of(http), http.RequestServices, limits, ct)).RequireRateLimiting(Limits.ComplaintPolicy);
        g.MapPost("/break/reveal", (HttpContext http, SandboxLimits limits, CancellationToken ct) =>
            BreakIt.RevealAsync(CellBinding.Of(http), limits, ct)).RequireRateLimiting(Limits.ComplaintPolicy);
        // The body is optional ({orderId, amount}); a bodiless POST is the card's default, $20 on order 10249.
        g.MapPost("/meanwhile", async (HttpContext http, CancellationToken ct) =>
        {
            // A JSON body may come chunked (no Content-Length): its content type says there is one.
            var body = http.Request.HasJsonContentType() && http.Request.ContentLength is not 0 ? await http.Request.ReadFromJsonAsync<MeanwhileRequest>(ct) : null;
            return Results.Ok(await BreakIt.MeanwhileAsync(CellBinding.Of(http), http.RequestServices, body, ct));
        });
        g.MapPost("/tamper", (HttpContext http, CancellationToken ct) => BreakIt.TamperAsync(CellBinding.Of(http), http.RequestServices, ct));

        // The shop's order page (design v2 screens 1 and 4). The order's history, the assistant's runs, what it sees and the
        // log's check are the library's own endpoints now (MapVetoable), read by its windows.
        g.MapGet("/orders/{id:int}", (HttpContext http, int id, CancellationToken ct) => Orders.GetAsync(http.RequestServices, id, ct));

        // Anything else under /sandbox is a 404, not the SPA's index.html.
        g.MapFallback(() => Results.NotFound());
        return g;
    }
}

/// <summary>
/// The cell's in-memory SQLite uses a shared cache: a read can meet a table lock while the assistant's dry run holds a write
/// transaction (SQLITE_LOCKED), or be aborted when that dry run rolls back. That is a moment, not an error: try again shortly
/// instead of answering 500 (CI flake on GET /sandbox/state; StressTests reproduces it).
/// </summary>
internal static class Busy
{
    public static async Task<T> RetryAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await read(); }
            catch (Exception ex) when (IsLock(ex) && attempt < 40)
            {
                await Task.Delay(25 + attempt * 5, ct);
            }
        }
    }

    /// <summary>
    /// SQLITE_BUSY (5), SQLITE_LOCKED (6), or SQLITE_ABORT (4: "abort due to ROLLBACK" - a dry run rolled back under a shared-cache
    /// read), also when EF wraps it. All three are moments in a shared cache; a read tried again sees committed data.
    /// </summary>
    public static bool IsLock(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 4 or 5 or 6 }) return true;
        return false;
    }
}
