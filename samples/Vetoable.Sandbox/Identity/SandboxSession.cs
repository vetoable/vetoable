using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Vetoable.Sandbox.Identity;

/// <summary>
/// The visitor's one cookie, "vsbx": which cell is theirs, signed and encrypted with Data Protection, HttpOnly, Secure,
/// SameSite=Strict. It is strictly necessary (no consent banner): there is no other cookie and no analytics cookie.
/// </summary>
public sealed class SandboxSession(IDataProtectionProvider protection)
{
    public const string Cookie = "vsbx";
    private readonly IDataProtector _protector = protection.CreateProtector("Vetoable.Sandbox.Session.v1");
    private readonly IDataProtector _tokens = protection.CreateProtector("Vetoable.Sandbox.Person.v1");

    /// <summary>
    /// A person's sign-in to the library's windows (the shipped @vetoable/elements, token sign-in): "this cell, as this person",
    /// signed and encrypted like the cookie. The windows send it as Authorization: Bearer, without the cookie; it names the cell.
    /// </summary>
    public string Token(string cellId, string personId) => _tokens.Protect($"{cellId}|{personId}");

    /// <summary>The cell and person in a valid token; null when it is not one this host issued.</summary>
    public (string Cell, string Person)? ReadToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        try
        {
            var parts = _tokens.Unprotect(header["Bearer ".Length..].Trim()).Split('|');
            return parts.Length == 2 ? (parts[0], parts[1]) : null;
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>The visitor's cell: the cookie (the sandbox's own SPA), else a person's token (the library's windows).</summary>
    public string? Cell(HttpRequest request) => Read(request) ?? ReadToken(request)?.Cell;

    /// <summary>The cell id in a valid cookie; null when there is none or it was not issued by this host.</summary>
    public string? Read(HttpRequest request)
    {
        if (!request.Cookies.TryGetValue(Cookie, out var value) || value.Length == 0) return null;
        try { return _protector.Unprotect(value); }
        catch (CryptographicException) { return null; }
    }

    public void Issue(HttpResponse response, string cellId) =>
        response.Cookies.Append(Cookie, _protector.Protect(cellId), new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true, // a session cookie: no Expires
        });
}
