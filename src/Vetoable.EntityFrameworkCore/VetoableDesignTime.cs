using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Vetoable.EntityFrameworkCore;

/// <summary>
/// A design-time host (ADR 0019 §2): build-time OpenAPI (<c>GetDocument.Insider</c>), the EF tools (<c>EF.IsDesignTime</c>,
/// <c>ef</c>, <c>dotnet-ef</c>) or a process marked with <c>VETOABLE_DESIGN_TIME=1</c> builds the app's host without a
/// database. Vetoable's hosted services then do nothing; the checks happen when the app really starts.
/// </summary>
internal static class VetoableDesignTime
{
    public const string Variable = "VETOABLE_DESIGN_TIME";

    /// <summary>For tests: a design-time host on this flow only.</summary>
    internal static readonly AsyncLocal<bool?> Override = new();

    public static bool IsActive =>
        Override.Value ?? Detect(Assembly.GetEntryAssembly()?.GetName().Name, EF.IsDesignTime, Environment.GetEnvironmentVariable(Variable));

    internal static bool Detect(string? entryAssembly, bool efDesignTime, string? variable) =>
        efDesignTime || variable is "1" || string.Equals(variable, "true", StringComparison.OrdinalIgnoreCase)
        || entryAssembly is "GetDocument.Insider" or "ef" or "dotnet-ef";
}

/// <summary>
/// At a real start, the semantic model is built before the app takes requests (ADR 0019 §2): a model Vetoable refuses stops
/// the start instead of the first request, and what it found (fields not shown, tables hidden) is in the startup log.
/// </summary>
internal sealed class VetoableModelCheck(IServiceProvider services) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        // ADR 0029 §7: self-approval switched on outside Development stops the start, with a plain message.
        if (services.GetRequiredService<VetoableOptions>() is var options && (options.SelfApprovalRefusal ?? options.ApplyLeaseRefusal) is { } refusal) throw new InvalidOperationException(refusal);
        if (!VetoableDesignTime.IsActive) services.GetRequiredService<SemanticModel>();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
