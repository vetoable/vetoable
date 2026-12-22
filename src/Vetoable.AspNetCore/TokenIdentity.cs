using System.Security.Claims;
using System.Text.Json;

namespace Vetoable.AspNetCore;

/// <summary>
/// Who is calling, read from the access token the host's own identity provider issued. Vetoable never logs anyone in.
/// <list type="bullet">
/// <item>User token (MCP client signed in as Jordan): subject = Jordan, the agent is this server's agent.</item>
/// <item>Delegation token (RFC 8693 token exchange): <c>act</c> = {"sub":"agent:refunds"}; it must name this server's agent.</item>
/// <item>Client-credentials token (no user): <c>client_id</c> / <c>azp</c> is the agent acting alone; it must be this server's agent.</item>
/// </list>
/// </summary>
public static class TokenIdentity
{
    public const string ActClaim = "act";

    /// <summary>Returns the subject (or null when the agent acts alone). Throws when the token belongs to another agent.</summary>
    public static Principal? ResolveSubject(ClaimsPrincipal user, string agentId, Func<ClaimsPrincipal, bool>? isPerson = null)
    {
        if (user.Identity?.IsAuthenticated != true) throw new VetoableForbiddenException("Not signed in.");
        if (VetoableClaims.IsCustomer(user)) throw new VetoableForbiddenException("A customer is not served over MCP."); // ADR 0016 §9

        var subject = VetoableClaims.UserId(user);
        var actor = Actor(user);
        var client = user.FindFirstValue("client_id") ?? user.FindFirstValue("azp") ?? user.FindFirstValue("appid") ?? user.FindFirstValue("cid"); // cid: Okta (Z1)

        if (actor is not null && actor != agentId)
            throw new VetoableForbiddenException("This token was issued for another agent.");

        // Fail closed (B7): a person only with a sign of a signed-in user and no sign of a machine.
        if (subject is null || (actor is null && (IsMachine(user, subject, client) || !(isPerson ?? HasUserSignIn)(user))))
        {
            // No user in the token: the agent itself.
            var machine = client ?? (subject?.EndsWith("@clients", StringComparison.Ordinal) == true ? subject[..^"@clients".Length] : subject);
            if (machine != agentId) throw new VetoableForbiddenException("This token was issued for another agent.");
            return null;
        }

        return Principal.Human(subject, user.FindFirstValue("name") ?? subject);
    }

    /// <summary>
    /// Fail closed: a token is a person only if nothing says it is a machine (B7). Machine signs: sub equals the client
    /// (generic client credentials), Auth0 "&lt;client&gt;@clients", Entra ID idtyp=app.
    /// </summary>
    private static bool IsMachine(ClaimsPrincipal user, string subject, string? client) =>
        subject == client
        || subject.EndsWith("@clients", StringComparison.Ordinal)
        || user.FindFirstValue("idtyp") == "app"
        || user.FindFirstValue("gty") == "client-credentials"
        || user.FindFirstValue("preferred_username")?.StartsWith("service-account-", StringComparison.Ordinal) == true;

    /// <summary>Signs that a user signed in: delegated scopes (Entra, Okta), Entra idtyp=user, or OIDC session claims.</summary>
    public static bool HasUserSignIn(ClaimsPrincipal user) =>
        user.HasClaim(c => c.Type is "scp" or "auth_time" or "sid" or "amr") || user.FindFirstValue("idtyp") == "user";

    /// <summary>RFC 8693 §4.1: the act claim is a JSON object whose sub is the acting party. Nested act (delegation chains) is not accepted.</summary>
    private static string? Actor(ClaimsPrincipal user)
    {
        var raw = user.FindFirstValue(ActClaim);
        if (raw is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty(ActClaim, out _))
                throw new VetoableForbiddenException("Delegation chains are not accepted.");
            return doc.RootElement.TryGetProperty("sub", out var sub) && sub.ValueKind == JsonValueKind.String
                ? sub.GetString()
                : throw new VetoableForbiddenException("The act claim has no sub.");
        }
        catch (JsonException) { throw new VetoableForbiddenException("The act claim is not valid JSON."); }
    }
}

/// <summary>
/// How a host marks who is a customer (ADR 0016 §9): the claim <see cref="Kind"/> = <see cref="Customer"/> on the user its
/// sign-in makes. Vetoable's staff endpoints and MCP refuse such a user; <see cref="CustomerOrNull"/> reads one.
/// </summary>
public static class VetoableClaims
{
    public const string Kind = "vetoable_kind", Customer = "customer";

    /// <summary>
    /// Who a signed-in user is, the same everywhere (API, MCP, windows, the user directory): the <c>sub</c> claim, else the
    /// name identifier (ASP.NET Core maps an OIDC <c>sub</c> to it, and Identity and cookie sign-ins have only it), else the
    /// user name. Null when there is none.
    /// </summary>
    public static string? UserId(ClaimsPrincipal? user) =>
        Clean(user?.FindFirstValue("sub")) ?? Clean(user?.FindFirstValue(ClaimTypes.NameIdentifier)) ?? Clean(user?.Identity?.Name);

    /// <summary>A claim value trimmed; one that is only white space is empty, so it falls through to the next source and is never an id.</summary>
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static bool IsCustomer(ClaimsPrincipal user) => user.FindFirst(Kind)?.Value == Customer;

    /// <summary>A signed-in customer, or null.</summary>
    public static Principal? CustomerOrNull(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && IsCustomer(user) && user.FindFirst("act") is null
        && VetoableClaims.UserId(user) is { } sub ? Principal.Customer(sub, user.FindFirstValue("name") ?? sub) : null;
}
