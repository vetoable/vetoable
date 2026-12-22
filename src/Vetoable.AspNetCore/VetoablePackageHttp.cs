using Microsoft.AspNetCore.Http;

namespace Vetoable.AspNetCore;

/// <summary>
/// The small public surface for the endpoints of a package (ADR 0026 point 23): who is signed in, the core's problem shape in Vetoable's words,
/// and the If-Match check. Inside <see cref="IVetoableEndpoints"/> an exception also becomes a problem: <see cref="VetoableNotFoundException"/> (404),
/// <see cref="VetoableForbiddenException"/> (403), <see cref="VetoableConflictException"/> (409), <see cref="VetoablePreconditionFailedException"/> (412),
/// <see cref="VetoableException"/> (422) and an <see cref="ArgumentException"/> (400).
/// </summary>
public static class VetoablePackageHttp
{
    /// <summary>The signed-in person: not a machine, not an agent acting for them, not a customer. Null: nobody (the group already answers 401 first).</summary>
    public static Principal? Person(HttpContext http) => ChangeSetEventStream.Person(http);

    /// <summary>The core's problem JSON (<see cref="VetoableProblem"/>) for this status, with a stable code from <see cref="VetoableProblemCodes"/>.</summary>
    public static IResult Problem(HttpContext http, int status, string detail) => VetoableEndpoint.Problem(http, status, detail);

    /// <summary>Writes the row's version as the response's ETag (<c>"v{n}"</c>), the shape If-Match reads back.</summary>
    public static void ETag(HttpContext http, long version) => http.Response.Headers.ETag = VetoableETag.For(version);

    /// <summary>
    /// Checks the request's <c>If-Match</c> against the version of the row the person is about to change. No header or <c>*</c>: passes (unconditional).
    /// A different version: <see cref="VetoablePreconditionFailedException"/> (412). A header that is not <c>"v{n}"</c>: <see cref="ArgumentException"/> (400).
    /// </summary>
    public static void IfMatch(HttpContext http, long currentVersion)
    {
        if (!VetoableETag.TryReadIfMatch(http.Request, out var expected)) throw new ArgumentException("If-Match must be \"v{version}\" (the ETag you got) or *.");
        if (expected is { } n && n != currentVersion) throw new VetoablePreconditionFailedException($"This changed since you saw it (version {n}, now {currentVersion}); nothing was done.");
    }
}
