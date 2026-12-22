namespace Vetoable.Sandbox.Api;

/// <summary>GET /sandbox/snippets: the code panel's fragments, cut from the real source files at build time (see Snippets/).</summary>
public static class Snippets
{
    private static readonly Lazy<string> Json = new(() =>
    {
        using var stream = typeof(Snippets).Assembly.GetManifestResourceStream("Vetoable.Sandbox.snippets.json")
                           ?? throw new InvalidOperationException("snippets.json was not embedded: the build cuts it from the sources.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static IResult Get() => Results.Text(Json.Value, "application/json");
}
