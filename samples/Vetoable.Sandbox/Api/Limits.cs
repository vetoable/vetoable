using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Vetoable.Sandbox.Api;

/// <summary>
/// ASP.NET's built-in rate limiter (design §5): writes and complaints per cell (the cell the request is bound to, by cookie or by token); new cells per IP
/// through <see cref="CellCreationLimiter"/>, which counts only a cell really made (a visitor whose cell is alive is never
/// limited by opening the page again). A 429 is answered as ProblemDetails with words a person reads.
/// </summary>
public static class Limits
{
    public const string ComplaintPolicy = "complaints";
    public const string SlowDown = "Slow down a little — try again in a few seconds.";

    public static IServiceCollection AddSandboxLimits(this IServiceCollection services, SandboxLimits limits)
    {
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var after))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(after.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await Results.Problem(detail: SlowDown, statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context.HttpContext);
            };
            o.AddPolicy(ComplaintPolicy, http => RateLimitPartition.GetFixedWindowLimiter(CellKey(http),
                _ => Window(limits.ComplaintsPer10MinutesPerCell, TimeSpan.FromMinutes(10))));
            // Every write to a cell, the library's approve/reject included.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
                IsCellWrite(http) ? RateLimitPartition.GetFixedWindowLimiter(CellKey(http), _ => Window(limits.WritesPerMinutePerCell, TimeSpan.FromMinutes(1)))
                    : RateLimitPartition.GetNoLimiter("reads"));
        });
        services.AddSingleton(new CellCreationLimiter(limits));
        return services;
    }

    internal static FixedWindowRateLimiterOptions Window(int permits, TimeSpan window) =>
        new() { PermitLimit = permits, Window = window, QueueLimit = 0, AutoReplenishment = true };

    /// <summary>
    /// The cell the request runs in: CellBinding (before the limiter) bound it from the cookie (the sandbox's SPA) or from a
    /// person's token (the library's windows, which send no cookie). Never the raw cookie: then every window's write, of every
    /// visitor, would share one bucket. A request no cell was bound to is answered by CellBinding before it gets here.
    /// </summary>
    internal static string CellKey(HttpContext http) => http.Features.Get<Cells.Cell>()?.Id ?? "no-cell";

    private static bool IsCellWrite(HttpContext http) =>
        !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
        && (http.Request.Path.StartsWithSegments("/vetoable") || http.Request.Path.StartsWithSegments("/sandbox"))
        && !http.Request.Path.StartsWithSegments("/sandbox/session") && !http.Request.Path.StartsWithSegments("/sandbox/reset");
}

/// <summary>
/// New cells per client address and minute. Asked only when a cell is about to be created, so a visitor with a live cell, or
/// someone reloading, never spends a permit; MaxCells still caps the replica as a whole.
/// </summary>
public sealed class CellCreationLimiter(SandboxLimits limits) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(ip =>
        RateLimitPartition.GetFixedWindowLimiter(ip, _ => Limits.Window(limits.CellsPerMinutePerIp, TimeSpan.FromMinutes(1))));

    /// <summary>Null when a cell may be made; otherwise the 429 to answer (with Retry-After).</summary>
    public IResult? Refuse(HttpContext http)
    {
        using var lease = _limiter.AttemptAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        if (lease.IsAcquired) return null;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var after))
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(after.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Problem(detail: Limits.SlowDown, statusCode: StatusCodes.Status429TooManyRequests);
    }

    public void Dispose() => _limiter.Dispose();
}
