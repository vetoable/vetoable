using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Vetoable.AspNetCore;

/// <summary>
/// A console section's script that lives in its package's assembly as an embedded resource (ADR 0026 point 24). The core serves it next to its own
/// bundle, <c>/vetoable/ui/ext/&lt;id&gt;/&lt;hash&gt;/module.js</c> (immutable) and <c>/vetoable/ui/ext/&lt;id&gt;/module.js</c> (revalidated), for anyone: it is
/// code, not data, and every window still reads its data through the API as the person. A request names only a registered section's id and a hash,
/// never a file, so the path cannot escape the resource.
/// </summary>
internal static class ConsoleModules
{
    public const string Prefix = "/vetoable/ui/ext";
    public const string FileName = "module.js";
    public const int MaxBytes = 1024 * 1024;

    internal sealed record Module(byte[] Bytes, string Hash, string ETag);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IVetoableConsoleExtension, Module> Cache = new();

    /// <summary>The module of a section, read once.</summary>
    public static Module Of(IVetoableConsoleExtension x) => Cache.GetValue(x, Read);

    /// <summary>Reads the resource or says why it cannot be served: missing, not a .js, too big. Called when the section is registered.</summary>
    public static Module Read(IVetoableConsoleExtension x)
    {
        var (assembly, name) = (x.ScriptAssembly, x.ScriptResource);
        if (assembly is null || string.IsNullOrEmpty(name)) throw new InvalidOperationException($"Console section '{x.Id}': ScriptAssembly and ScriptResource go together.");
        if (!name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Console section '{x.Id}': the script resource '{name}' must be a .js file.");
        using var stream = assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"Console section '{x.Id}': {assembly.GetName().Name} has no embedded resource '{name}'.");
        if (stream.Length > MaxBytes) throw new InvalidOperationException($"Console section '{x.Id}': the script resource is over {MaxBytes / 1024} KiB.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
        return new Module(bytes, hash, $"\"{hash}\"");
    }

    public static string PathOf(string id, string hash, string pathBase = "") => $"{pathBase.TrimEnd('/')}{Prefix}/{id}/{hash}/{FileName}";

    /// <summary>The routes of every section that has an embedded script. The bytes are read once, here.</summary>
    public static void Map(IEndpointRouteBuilder app, IEnumerable<IVetoableConsoleExtension> sections)
    {
        foreach (var x in sections.Where(x => x.ScriptResource is not null))
        {
            var module = Of(x);
            var group = app.MapGroup($"{Prefix}/{x.Id}");
            group.MapGet($"/{{hash}}/{FileName}", (HttpContext http, string hash) =>
                string.Equals(hash, module.Hash, StringComparison.Ordinal) ? Serve(http, module, immutable: true) : Results.NotFound());
            group.MapGet($"/{FileName}", (HttpContext http) => Serve(http, module, immutable: false));
            group.AllowAnonymous();
            group.ExcludeFromDescription();
        }
    }

    private static IResult Serve(HttpContext http, Module module, bool immutable)
    {
        var headers = http.Response.Headers;
        headers.ETag = module.ETag;
        headers.CacheControl = immutable ? "public, max-age=31536000, immutable" : "no-cache";
        headers.XContentTypeOptions = "nosniff";
        headers.AccessControlAllowOrigin = "*"; // the same as the core's bundle: a public file
        var asked = http.Request.Headers.IfNoneMatch;
        if (asked.Count > 0 && EntityTagHeaderValue.TryParseList(asked, out var tags) &&
            tags.Any(t => t.Equals(EntityTagHeaderValue.Any) || t.Tag.Equals(module.ETag)))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Bytes(module.Bytes, "text/javascript; charset=utf-8");
    }
}
