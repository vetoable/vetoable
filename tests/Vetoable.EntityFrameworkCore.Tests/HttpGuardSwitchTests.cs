using System.Diagnostics;

namespace Vetoable.EntityFrameworkCore.Tests;

/// <summary>
/// Review A-3: the HTTP guard hears HttpClient's diagnostics; a host that switches them off (for quieter logs) would silence it.
/// The startup canary sends a request that cannot leave and stops Vetoable when the guard did not refuse it.
/// </summary>
public class HttpGuardSwitchTests
{
    public const string Variable = "DOTNET_SYSTEM_NET_HTTP_ENABLEACTIVITYPROPAGATION";

    private static bool DiagnosticsOff => Environment.GetEnvironmentVariable(Variable) is "0" or "false";

    /// <summary>Meaningful only in a process started with the switch off (the test below starts one).</summary>
    [Fact]
    public async Task With_HttpClient_diagnostics_off_the_canary_stops_Vetoable()
    {
        if (!DiagnosticsOff) return;
        await using var shop = new Shop();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" }), Principal.Human("jordan"), InitiatorKind.Human));
        Assert.Contains("HttpClient's diagnostics are off", ex.Message);
        Assert.Equal(0, shop.Query(db => db.Set<ChangeSetRow>().Count()));
    }

    [Fact]
    public async Task With_HttpClient_diagnostics_on_the_canary_passes()
    {
        if (DiagnosticsOff) return;
        await using var shop = new Shop();
        await shop.Vetoable.ProposeAsync(shop.Actions.Call("refunds.issue", new { orderId = 1048, amount = 5m, reason = "late" }), Principal.Human("jordan"), InitiatorKind.Human);
    }

    [Fact]
    public async Task A_process_with_the_switch_off_is_stopped_by_the_canary()
    {
        if (DiagnosticsOff) return; // the child itself
        var dll = typeof(HttpGuardSwitchTests).Assembly.Location;
        var start = new ProcessStartInfo("dotnet", $"test \"{dll}\" --filter \"FullyQualifiedName~{nameof(HttpGuardSwitchTests)}.{nameof(With_HttpClient_diagnostics_off_the_canary_stops_Vetoable)}\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        start.Environment[Variable] = "0";
        using var child = Process.Start(start)!;
        // Both pipes at once: reading one to the end first blocks when the child fills the other.
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        // A grandchild that still holds a pipe would keep the reads open for ever: bounded, as PackageMinimumsTests does.
        string output;
        try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(30)); output = await stdout + await stderr; }
        catch (TimeoutException) { output = "(output not read: a child process still holds the pipes)"; }
        Assert.True(child.ExitCode == 0, output);
        Assert.Contains("Passed: 1", output.Replace("Passed:     1", "Passed: 1"));
    }
}
