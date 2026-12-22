using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Vetoable.AspNetCore;

/// <summary>What every endpoint of the API does around its own work: who asks, CSRF, exceptions as problems (ADR 0015 §3-4).</summary>
internal static class VetoableEndpoint
{
    public static async Task<IResult> Run(HttpContext http, Func<HttpContext, Principal?> who,
        Func<Principal, IServiceProvider, CancellationToken, Task<IResult>> body, bool staffOnly = true)
    {
        if (who(http) is not { } me) return VetoableHttp.Unauthenticated(http);
        if (!VetoableCsrf.Passes(http.Request)) return VetoableHttp.CsrfHeaderMissing(http); // before anything runs (ADR 0015 §4)
        if (staffOnly && !await VetoableStaff.PassesAsync(http.RequestServices, http.User)) return NotStaff(http); // ADR 0016 §9
        try { return await body(me, http.RequestServices, http.RequestAborted); }
        catch (VetoableForbiddenException ex) { return Problem(http, StatusCodes.Status403Forbidden, ex.Message); }
        catch (VetoableNotFoundException ex) { return Problem(http, StatusCodes.Status404NotFound, ex.Message); }
        catch (VetoableConflictException ex) { return Problem(http, StatusCodes.Status409Conflict, ex.Message); }
        catch (VetoablePreconditionFailedException ex) { return Problem(http, StatusCodes.Status412PreconditionFailed, ex.Message); }
        catch (ConcurrencyConflictException ex) { return Problem(http, StatusCodes.Status409Conflict, ex.Message); }
        catch (InvalidTransitionException ex) { return Problem(http, StatusCodes.Status409Conflict, ex.Message); }
        catch (VetoableTransientException ex) { return Problem(http, StatusCodes.Status503ServiceUnavailable, ex.Message); }
        catch (VetoableException ex) { return Problem(http, StatusCodes.Status422UnprocessableEntity, ex.Message); }
        catch (BusinessRuleException ex) { return Problem(http, StatusCodes.Status422UnprocessableEntity, ex.Message); }
        catch (Exception ex) when (ex is ArgumentException or JsonException) { return Problem(http, StatusCodes.Status400BadRequest, "The request is not valid."); }
        catch (Exception ex) when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
        {
            // Anything else is a failure of the store or a bug: a plain 500 in every environment, no message, type or stack; the log has them.
            http.RequestServices.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Vetoable")
                .LogError(ex, "A request to {Path} failed with {Type}; the caller was told only that it failed.", http.Request.Path, ex.GetType().Name);
            return Problem(http, StatusCodes.Status500InternalServerError, "Something went wrong on the server. The details are in the application's log.");
        }
    }

    public static IResult Problem(HttpContext http, int status, string detail) => VetoableHttp.Problem(http, status, status switch
    {
        StatusCodes.Status400BadRequest => VetoableProblemCodes.BadRequest,
        StatusCodes.Status403Forbidden => VetoableProblemCodes.Forbidden,
        StatusCodes.Status404NotFound => VetoableProblemCodes.NotFound,
        StatusCodes.Status409Conflict => VetoableProblemCodes.Conflict,
        StatusCodes.Status412PreconditionFailed => VetoableProblemCodes.VersionMismatch,
        StatusCodes.Status503ServiceUnavailable => VetoableProblemCodes.Unavailable,
        StatusCodes.Status500InternalServerError => VetoableProblemCodes.Failed,
        _ => VetoableProblemCodes.Refused,
    }, detail);

    public static IResult NotStaff(HttpContext http) =>
        Problem(http, StatusCodes.Status403Forbidden, "This is for the staff of this site (the vetoable:staff policy).");

    public static IResult BadRequest(HttpContext http, string detail) => Problem(http, StatusCodes.Status400BadRequest, detail);

    /// <summary>1..max, default when absent; null when out of range.</summary>
    public static int? Limit(int? limit, int fallback = 50, int max = 100) => (limit ?? fallback) is var n && n >= 1 && n <= max ? n : null;
}
