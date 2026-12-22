using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vetoable;

namespace Examples.Tests;

/// <summary>
/// One example app, started from its own Program.cs with its own appsettings.json, in Development as its page says to run it.
/// Only three things differ from `dotnet run`: the database is a private in-memory SQLite one (the page's is the file shop.db),
/// the app's own outgoing HTTP calls land on the app itself (the page's address, localhost:5178, is this app), and the
/// background delivery looks for work more often, so a test does not wait seconds for it.
/// </summary>
public sealed class ExampleApp<TProgram> : WebApplicationFactory<TProgram> where TProgram : class
{
    private readonly string _cs;
    private readonly SqliteConnection _keep;

    /// <summary>Every log line the app wrote, as "Category: message".</summary>
    public ConcurrentQueue<string> Log { get; } = new();

    /// <summary>A fresh private database; or, with <paramref name="database"/>, one an earlier start of the app left behind.</summary>
    public ExampleApp(string? database = null)
    {
        _cs = database ?? NewDatabase();
        _keep = new SqliteConnection(_cs);
        _keep.Open(); // an in-memory database lives as long as one connection to it
    }

    /// <summary>The connection string of a new in-memory database; it lives while one connection to it is open.</summary>
    public static string NewDatabase() => $"Data Source=file:example{Guid.NewGuid():N}?mode=memory&cache=shared";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Shop", _cs);
        builder.ConfigureLogging(l => l.AddProvider(new Capture(Log)));
        builder.ConfigureTestServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(VetoableBackgroundOptions)))
                ((VetoableBackgroundOptions)d.ImplementationInstance!).Interval = TimeSpan.FromMilliseconds(50);
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(sp => ((TestServer)sp.GetRequiredService<IServer>()).CreateHandler()));
        });
    }

    /// <summary>Waits until the log has a line that holds <paramref name="text"/>, and returns it.</summary>
    public async Task<string> LoggedAsync(string text, int seconds = 30)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(50))
            if (Log.FirstOrDefault(l => l.Contains(text, StringComparison.Ordinal)) is { } line) return line;
        throw new Xunit.Sdk.XunitException($"The log never said \"{text}\".");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _keep.DisposeAsync();
    }

    private sealed class Capture(ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Line(categoryName, lines);
        public void Dispose() { }

        private sealed class Line(string category, ConcurrentQueue<string> lines) : ILogger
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
