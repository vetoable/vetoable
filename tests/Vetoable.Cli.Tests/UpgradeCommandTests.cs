using Vetoable.EntityFrameworkCore;

namespace Vetoable.Cli.Tests;

/// <summary>`vetoable upgrade --script` (ADR 0025 §6): starts the app once with the variable the library reads, and changes nothing else.</summary>
public class UpgradeCommandTests
{
    [Fact]
    public void The_app_is_started_with_the_variable_the_library_reads_and_a_free_port()
    {
        var psi = Upgrade.StartInfo("/work/shop", "/tmp/out.sql");
        Assert.Equal(VetoableUpgrade.ScriptVariable, Upgrade.Variable);
        Assert.Equal("VETOABLE_UPGRADE_SCRIPT", Upgrade.Variable);
        Assert.Equal("/tmp/out.sql", psi.Environment[Upgrade.Variable]);
        Assert.Equal("http://127.0.0.1:0", psi.Environment["ASPNETCORE_URLS"]);
        Assert.Equal(["run", "--project", "/work/shop"], psi.ArgumentList);
        Assert.False(psi.Environment.ContainsKey("VETOABLE_INIT")); // not init: it writes no vetoable.json
    }

    [Fact]
    public async Task Without_script_it_says_that_the_app_upgrades_itself_and_starts_nothing()
    {
        var error = new StringWriter();
        var was = Console.Error;
        Console.SetError(error);
        try { Assert.Equal(2, await Upgrade.RunAsync(["upgrade"])); }
        finally { Console.SetError(was); }
        Assert.Contains("--script", error.ToString());
        Assert.Contains("UpgradeTables", error.ToString());
    }
}
