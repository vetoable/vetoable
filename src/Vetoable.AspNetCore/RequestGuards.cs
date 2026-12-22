using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Vetoable.AspNetCore;

/// <summary>
/// CSRF for Vetoable's writes (ADR 0015 §4, design §8). A write that is not authenticated by <c>Authorization: Bearer</c> must
/// carry <c>X-Vetoable-Request</c>: a cross-site form cannot set it, a cross-origin fetch cannot send it without a preflight
/// the host does not allow. Only Bearer is exempt: cookies, Windows auth and other schemes are sent by the browser on its own.
/// Hosts may use <see cref="Passes"/> for their own endpoints too.
/// </summary>
public static class VetoableCsrf
{
    public const string Header = "X-Vetoable-Request";

    public static bool Passes(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)
        || IsBearer(request.Headers.Authorization)
        || request.Headers[Header].Any(v => !string.IsNullOrWhiteSpace(v));

    private static bool IsBearer(StringValues authorization) =>
        authorization.Count == 1 && authorization[0] is { } a && a.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && a.Length > 7;
}

/// <summary>The version a person decided on (ADR 0015 §5): <c>ETag</c> and <c>If-Match</c> are <c>"v{version}"</c>.</summary>
public static class VetoableETag
{
    public static string For(long version) => $"\"v{version.ToString(CultureInfo.InvariantCulture)}\"";

    /// <summary>
    /// No If-Match or <c>*</c>: null (unconditional). One strong <c>"v{n}"</c>: n. Anything else (a weak tag, a list, another
    /// shape): false, a bad request.
    /// </summary>
    public static bool TryReadIfMatch(HttpRequest request, out long? version)
    {
        version = null;
        var values = request.Headers.IfMatch;
        if (values.Count == 0) return true;
        if (values.Count > 1) return false;
        var v = values[0]!.Trim();
        if (v == "*") return true;
        if (v.Length < 4 || !v.StartsWith("\"v", StringComparison.Ordinal) || !v.EndsWith('"')) return false;
        if (!long.TryParse(v[2..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return false;
        version = n;
        return true;
    }
}
