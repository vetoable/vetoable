using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>VETOABLE_INIT and the console are the process's: these tests run alone.</summary>
[CollectionDefinition("process-environment", DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

/// <summary>
/// `vetoable init` (ADR 0011 §5, retro S4-13): the app started for init writes the suggestions and stops - in
/// Development only, never at design time, and always next to the file the app reads, never into it.
/// </summary>
[Collection("process-environment")]
public class InitServiceTests
{
    private sealed class Lifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        public bool Stopped { get; private set; }
        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => Stopped = true;
        public void Start() => _started.Cancel();
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "shop";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static async Task<(string Out, string Err, Lifetime Life)> Start(string path, string environment, bool designTime = false)
    {
        await using var shop = new Shop();
        var life = new Lifetime();
        var service = new VetoableInitService<ShopDb>(shop.Services.GetRequiredService<IServiceScopeFactory>(), life, new Env(environment));
        var (o, e) = (Console.Out, Console.Error);
        var (outWriter, errWriter) = (new StringWriter(), new StringWriter());
        Environment.SetEnvironmentVariable(VetoableInit.Variable, path);
        Console.SetOut(outWriter);
        Console.SetError(errWriter);
        try
        {
            VetoableDesignTime.Override.Value = designTime;
            await service.StartAsync(default);
            await service.StopAsync(default);
            life.Start();
        }
        finally
        {
            VetoableDesignTime.Override.Value = null;
            Console.SetOut(o);
            Console.SetError(e);
            Environment.SetEnvironmentVariable(VetoableInit.Variable, null);
        }
        return (outWriter.ToString(), errWriter.ToString(), life);
    }

    private static string Folder() => Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public async Task In_development_it_writes_the_suggestions_beside_the_file_the_app_reads_and_stops_the_app_once_it_has_started()
    {
        var dir = Folder();
        var path = Path.Combine(dir, "vetoable.json");
        var target = Path.Combine(dir, "vetoable.suggested.json");
        var (output, _, life) = await Start(path, Environments.Development);
        Assert.Equal($"vetoable: suggestions written to {target}; nothing in it is in force - the app reads only {path}. Copy what you keep.", output.Trim());
        Assert.True(VetoableJson.Load(target)!.Field("Shipment", "CreatedAt")!.ReadOnly);
        Assert.False(File.Exists(path)); // the file the app reads is not made: nothing is on until a person keeps it (README, ADR 0011 §5)
        Assert.True(life.Stopped);
        Directory.Delete(dir, true);
    }

    /// <summary>
    /// vetoable.suggested.json is read by a person: its notes say 'CreatedAt' with plain apostrophes (they used to be \u0027).
    /// </summary>
    [Fact]
    public async Task The_suggested_file_has_plain_apostrophes_in_its_notes()
    {
        var dir = Folder();
        var path = Path.Combine(dir, "vetoable.json");
        await Start(path, Environments.Development);
        var text = File.ReadAllText(Path.Combine(dir, "vetoable.suggested.json"));
        Assert.Contains("\"source\": \"suggested by init: the name 'CreatedAt' looks set by the app; check it\"", text);
        Assert.DoesNotContain("\\u0027", text);
        Directory.Delete(dir, true);
    }

    /// <summary>
    /// The relaxed writer leaves ', &lt;, &gt; and &amp; as they are and still escapes what would break JSON (the quote, the
    /// backslash, a line break): whatever a name from the app's model holds, the file is JSON that reads back the same.
    /// </summary>
    [Fact]
    public void Whatever_a_name_holds_the_suggested_file_is_json_that_reads_back_the_same()
    {
        const string entity = "Order<T>&Co's \"x\" \\ </script>\n";
        const string field = "<b>'&\"\\";
        var json = new VetoableJson { Entities = { [entity] = new VetoableJson.JsonEntity { Fields = { [field] = new VetoableJson.JsonField { Hidden = true, Source = "the name '<b>' & \"co\"" } } } } };
        var text = VetoableJson.WriteForReading(json);
        Assert.Contains("\"Order<T>&Co's \\\"x\\\" \\\\ </script>\\n\"", text); // quote, backslash and line break escaped; the rest plain
        Assert.DoesNotContain("\\u0027", text);
        Assert.DoesNotContain("\\u003C", text, StringComparison.OrdinalIgnoreCase);
        var read = VetoableJson.Parse(text);
        Assert.True(read.Field(entity, field)!.Hidden);
        Assert.Equal("the name '<b>' & \"co\"", read.Field(entity, field)!.Source);
        Assert.Equal(VetoableJson.Write(read), VetoableJson.Write(json)); // the same content as the strict writer's
    }

    /// <summary>What a person wrote stays byte for byte - comments or not - and the suggested file is the whole file as it would be.</summary>
    [Theory]
    [InlineData("{ // mine\n }")]
    [InlineData("""{ "entities": { "Shipment": { "description": "A parcel on its way" } } }""")]
    public async Task The_file_the_app_reads_is_never_rewritten(string mine)
    {
        var dir = Folder();
        var path = Path.Combine(dir, "vetoable.json");
        File.WriteAllText(path, mine);
        await Start(path, Environments.Development);
        Assert.Equal(mine, File.ReadAllText(path));
        Assert.Null(VetoableJson.Load(path)!.Field("Shipment", "CreatedAt")); // not in force
        var suggested = VetoableJson.Load(Path.Combine(dir, "vetoable.suggested.json"))!;
        Assert.NotNull(suggested.Field("Shipment", "CreatedAt"));
        if (!mine.Contains("//")) Assert.Equal("A parcel on its way", suggested.Entities["Shipment"].Description); // renaming it loses nothing
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task With_everything_kept_a_second_run_says_there_is_nothing_new_and_writes_no_file()
    {
        var dir = Folder();
        var path = Path.Combine(dir, "vetoable.json");
        var target = Path.Combine(dir, "vetoable.suggested.json");
        await Start(path, Environments.Development);
        File.Move(target, path); // the person keeps them all
        var (output, _, life) = await Start(path, Environments.Development);
        Assert.Equal(VetoableInit.NothingNew, output.Trim());
        Assert.False(File.Exists(target));
        Assert.True(life.Stopped);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Outside_development_or_at_design_time_it_writes_nothing_and_the_app_runs_on()
    {
        var dir = Folder();
        var path = Path.Combine(dir, "vetoable.json");
        var (output, error, life) = await Start(path, Environments.Production);
        Assert.Equal($"vetoable: {VetoableInit.Variable} is set in Production; ignored (init runs in Development only).", error.Trim());
        Assert.Equal(("", false, false), (output, Directory.EnumerateFileSystemEntries(dir).Any(), life.Stopped));

        (output, error, life) = await Start(path, Environments.Development, designTime: true);
        Assert.Equal(("", "", false, false), (output, error, Directory.EnumerateFileSystemEntries(dir).Any(), life.Stopped));
        Directory.Delete(dir, true);
    }
}
