using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace Vetoable.AspNetCore;

/// <summary>
/// The JSON of Vetoable's HTTP API (ADR 0015 §2): web names, enums as names, strict numbers. Responses are written with these
/// options, never the host's, so a host's <c>ConfigureHttpJsonOptions</c> cannot change the contract in openapi/vetoable.json.
/// </summary>
public static class VetoableHttpJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>Puts Vetoable's choices on other options (a host's, or a test's OpenAPI generator).</summary>
    public static void CopyTo(JsonSerializerOptions target)
    {
        target.PropertyNamingPolicy = Options.PropertyNamingPolicy;
        target.NumberHandling = Options.NumberHandling;
        if (!target.Converters.OfType<JsonStringEnumConverter>().Any()) target.Converters.Add(new JsonStringEnumConverter());
    }

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.Strict };
        o.Converters.Add(new JsonStringEnumConverter());
        o.MakeReadOnly(populateMissingResolver: true);
        return o;
    }
}

/// <summary>Every error of the API (ADR 0015 §3): <see cref="Detail"/> is written for people, <see cref="Code"/> is stable.</summary>
public sealed record VetoableProblem(string Title, int Status, string Detail, string Code, string TraceId);

/// <summary>412 (ADR 0015 §5): the change moved on since the person saw it; <see cref="Current"/> is how they see it now.</summary>
internal sealed record VersionMismatchProblem(string Title, int Status, string Detail, string Code, string TraceId, PersonChangeSet Current);

/// <summary>The stable codes of <see cref="VetoableProblem"/>.</summary>
public static class VetoableProblemCodes
{
    public const string Unauthenticated = "unauthenticated";
    public const string NotFound = "not-found";
    public const string BadRequest = "bad-request";
    public const string Forbidden = "forbidden";
    public const string Conflict = "conflict";
    public const string Refused = "refused";
    public const string Failed = "failed";
    public const string Unavailable = "unavailable";
    public const string CsrfHeaderMissing = "csrf-header-missing";
    public const string VersionMismatch = "version-mismatch";
    public const string RateLimited = "rate-limited";
    public const string Misconfigured = "misconfigured";
}

/// <summary>Answers of the API in Vetoable's JSON, and the OpenAPI metadata the contract test reads.</summary>
internal static class VetoableHttp
{
    public const string ProblemContentType = "application/problem+json";

    public static IResult Json<T>(T value, int status = StatusCodes.Status200OK) =>
        Results.Json(value, VetoableHttpJson.Options, statusCode: status);

    public static IResult Problem(HttpContext http, int status, string code, string detail) =>
        Results.Json(new VetoableProblem(ReasonPhrases.GetReasonPhrase(status), status, detail, code, TraceId(http)),
            VetoableHttpJson.Options, ProblemContentType, status);

    /// <summary>Nobody signed in: "sign in". Someone signed in whose sign-in is not a person's (a plain test sign-in without the
    /// claims of a real one, a customer, an agent's token): say so, because "sign in" is no help to someone who just did.</summary>
    public static IResult Unauthenticated(HttpContext http) =>
        Problem(http, StatusCodes.Status401Unauthorized, VetoableProblemCodes.Unauthenticated,
            http.User.Identity?.IsAuthenticated == true
                ? "You are signed in, but not as a staff person Vetoable accepts. A person's sign-in is a user's own cookie or token: it carries one of the claims amr, auth_time, sid or scp (or idtyp=user), and it is not a customer's or an agent's. See docs/who-can-do-what.md."
                : "Sign in as a person to use this.");

    public static IResult NotFound(HttpContext http) =>
        Problem(http, StatusCodes.Status404NotFound, VetoableProblemCodes.NotFound, "There is no such change, or you may not see it.");

    public static IResult CsrfHeaderMissing(HttpContext http) =>
        Problem(http, StatusCodes.Status403Forbidden, VetoableProblemCodes.CsrfHeaderMissing,
            $"Send the header {VetoableCsrf.Header}: 1 with every write that is not authenticated by a Bearer token.");

    public static IResult VersionMismatch(HttpContext http, PersonChangeSet current)
    {
        http.Response.Headers.ETag = VetoableETag.For(current.Version);
        const int status = StatusCodes.Status412PreconditionFailed;
        return Results.Json(new VersionMismatchProblem(ReasonPhrases.GetReasonPhrase(status), status,
                "This change moved on since you saw it; nothing was done. Here is how it is now.", VetoableProblemCodes.VersionMismatch,
                TraceId(http), current),
            VetoableHttpJson.Options, ProblemContentType, status);
    }

    private static string TraceId(HttpContext http) => Activity.Current?.Id ?? http.TraceIdentifier;

    /// <summary>The documented answer and the problems this endpoint may answer (ADR 0015 §1).</summary>
    public static RouteHandlerBuilder Answers<T>(this RouteHandlerBuilder b, int status, params int[] problems)
    {
        b.Produces<T>(status);
        return b.Problems(problems);
    }

    public static RouteHandlerBuilder Problems(this RouteHandlerBuilder b, params int[] problems)
    {
        foreach (var p in problems) b.Produces<VetoableProblem>(p, ProblemContentType);
        return b;
    }
}
