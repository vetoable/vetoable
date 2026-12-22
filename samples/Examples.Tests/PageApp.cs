extern alias appoutbox;

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vetoable.AspNetCore;
using Vetoable.EntityFrameworkCore;

namespace Examples.Tests;

/// <summary>
/// A small app for a page that shows a piece of <c>vetoable.json</c> or an attribute instead of a whole example: the test's own
/// DbContext and actions, the page's JSON as the app's vetoable.json file, the examples' trial sign-in, and Vetoable's API on a
/// test server. Like the examples it is written with the public API only.
/// </summary>
public sealed class PageApp<TContext> : IAsyncDisposable where TContext : DbContext
{
    private readonly SqliteConnection _keep;
    private readonly string _folder;
    private readonly WebApplication _app;

    public IServiceProvider Services => _app.Services;

    /// <summary>Every log line the app wrote, as "Category: message".</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Log { get; } = new();

    private PageApp(WebApplication app, SqliteConnection keep, string folder, System.Collections.Concurrent.ConcurrentQueue<string> log) => (_app, _keep, _folder, Log) = (app, keep, folder, log);

    /// <summary>Starts the app. <paramref name="json"/> is the whole vetoable.json (null: none); <paramref name="settings"/> is appsettings ("Vetoable:Approvers:0" = "marcus").</summary>
    public static async Task<PageApp<TContext>> StartAsync(string? json, Action<VetoableBuilder>? vetoable = null, Action<TContext>? seed = null,
        Dictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null, Action<IServiceProvider, DbContextOptionsBuilder>? database = null,
        Action<WebApplication>? map = null, string environment = "Development", bool staffPolicy = true)
    {
        var cs = $"Data Source=file:page{Guid.NewGuid():N}?mode=memory&cache=shared";
        var keep = new SqliteConnection(cs);
        keep.Open();
        var folder = Directory.CreateTempSubdirectory("vetoable-page-").FullName;
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        b.WebHost.UseTestServer();
        b.Logging.ClearProviders();
        b.Logging.AddProvider(new Capture(log));
        b.Configuration.AddInMemoryCollection(settings ?? new() { ["Vetoable:Approvers:0"] = "marcus", ["Vetoable:Approvers:1"] = "nora" });
        b.Services.AddHttpContextAccessor();
        b.Services.AddDbContext<TContext>((sp, o) => { o.UseSqlite(cs); database?.Invoke(sp, o); });
        services?.Invoke(b.Services);
        b.Services.AddVetoable<TContext>(v =>
        {
            if (json is not null)
            {
                var file = Path.Combine(folder, "vetoable.json");
                File.WriteAllText(file, json);
                v.UseJsonFile(file);
            }
            vetoable?.Invoke(v);
        });
        b.Services.AddAuthorization(o => { if (staffPolicy) o.AddPolicy("vetoable:staff", p => p.RequireRole("staff")); });
        b.Services.AddAuthentication("trial").AddScheme<AuthenticationSchemeOptions, appoutbox::TrialSignIn>("trial", null);
        var app = b.Build();
        try
        {
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapVetoable();
            map?.Invoke(app);
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TContext>();
                db.Database.EnsureCreated();
                seed?.Invoke(db);
                db.SaveChanges();
            }
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            keep.Dispose();
            Directory.Delete(folder, recursive: true);
            throw;
        }
        return new PageApp<TContext>(app, keep, folder, log);
    }

    /// <summary>A client signed in as <paramref name="who"/> (null: nobody), with the header every write needs.</summary>
    public HttpClient As(string? who)
    {
        var http = _app.GetTestClient();
        if (who is not null) http.DefaultRequestHeaders.Add("X-Trial-User", who);
        http.DefaultRequestHeaders.Add("X-Vetoable-Request", "1");
        return http;
    }

    /// <summary>POST /vetoable/changesets as <paramref name="who"/>: the status and the answer.</summary>
    public async Task<(int Status, JsonElement Body)> SuggestAsync(string who, string action, object arguments)
    {
        using var answer = await As(who).PostAsJsonAsync("/vetoable/changesets", new { action, arguments });
        return ((int)answer.StatusCode, await answer.Content.ReadFromJsonAsync<JsonElement>());
    }

    /// <summary>POST /vetoable/changesets/{id}/approve as <paramref name="who"/>.</summary>
    public async Task<(int Status, JsonElement Body)> ApproveAsync(string who, JsonElement suggestion)
    {
        using var answer = await As(who).PostAsync($"/vetoable/changesets/{suggestion.GetProperty("id").GetString()}/approve", null);
        return ((int)answer.StatusCode, await answer.Content.ReadFromJsonAsync<JsonElement>());
    }

    /// <summary>The field of a card's change: (before, after) as people read them.</summary>
    public static (string? Before, string? After) Field(JsonElement card, string entity, string field)
    {
        var f = FieldOf(card, entity, field) ?? throw new Xunit.Sdk.XunitException($"The card has no {entity}.{field}:\n{card}");
        return (f.GetProperty("before").GetString(), f.GetProperty("after").GetString());
    }

    public static JsonElement? FieldOf(JsonElement card, string entity, string field)
    {
        foreach (var change in card.GetProperty("changes").EnumerateArray().Where(c => c.GetProperty("entity").GetString() == entity))
            foreach (var f in change.GetProperty("fields").EnumerateArray())
                if (f.GetProperty("field").GetString() == field) return f;
        return null;
    }

    public T Read<T>(Func<TContext, T> read)
    {
        using var scope = _app.Services.CreateScope();
        return read(scope.ServiceProvider.GetRequiredService<TContext>());
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _keep.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Line(categoryName, lines);
        public void Dispose() { }

        private sealed class Line(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel)) lines.Enqueue($"{category}: {formatter(state, exception)}");
            }
        }
    }
}

/// <summary>
/// The pieces of vetoable.json a page shows: a <c>```jsonc</c> or <c>```json</c> block under a line
/// <c>&lt;!-- vetoable-json: name --&gt;</c>. A test takes the block from the page by its name, never from a copy.
/// </summary>
public static partial class DocJson
{
    /// <summary>The block as the page shows it.</summary>
    public static string Block(string doc, string name)
    {
        var m = Regex.Match(DocScript.Read(doc), $@"<!-- vetoable-json: {Regex.Escape(name)} -->\n```jsonc?\n(?<code>.*?)```", RegexOptions.Singleline);
        Assert.True(m.Success, $"{doc}: no <!-- vetoable-json: {name} --> block");
        return m.Groups["code"].Value;
    }

    /// <summary>The block as a whole file: a piece (<c>"entities": { ... }</c>) is put in braces.</summary>
    public static string File(string doc, string name)
    {
        var block = Block(doc, name).Trim();
        return block.StartsWith('{') ? block : "{\n" + block + "\n}";
    }

    /// <summary>Every (page, name) of the customer docs.</summary>
    public static IReadOnlyList<(string Doc, string Name)> All() =>
        Directory.EnumerateFiles(Path.Combine(DocScript.Root, "docs"), "*.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(DocScript.Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)
            .SelectMany(d => Marker().Matches(DocScript.Read(d)).Select(m => (d, m.Groups["name"].Value))).ToList();

    [GeneratedRegex(@"<!-- vetoable-json: (?<name>[\w-]+) -->")]
    private static partial Regex Marker();
}
