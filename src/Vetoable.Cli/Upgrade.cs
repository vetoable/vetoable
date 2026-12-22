using System.Diagnostics;

namespace Vetoable.Cli;

/// <summary>
/// <c>vetoable upgrade --script</c> (ADR 0025 §6): starts the app once with VETOABLE_UPGRADE_SCRIPT; the app reads the stamp of
/// Vetoable's tables, writes the SQL of the pending steps and stops. In this mode Vetoable changes nothing (no upgrade, no
/// sweeper, no dispatcher), but the app's OWN startup code still runs, as with `init`: run it where that is safe. The app uses
/// its own connection settings: nothing is configured twice.
/// </summary>
internal static class Upgrade
{
    public const string Variable = UpgradeVariable.Name; // the same file is compiled into the library

    public static ProcessStartInfo StartInfo(string dir, string scriptFile)
    {
        var psi = new ProcessStartInfo("dotnet", ["run", "--project", dir]) { RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment[Variable] = scriptFile;
        psi.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0"; // any free port: the app only starts to write and stop
        return psi;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        string Opt(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? "";
        if (!args.Contains("--script"))
        {
            Console.Error.WriteLine("vetoable upgrade: use --script to print the SQL of the pending upgrade. Without it the app upgrades the tables itself at startup (UpgradeTables, on by default).");
            return 2;
        }
        var dir = Path.GetFullPath(Opt("--project") is { Length: > 0 } p ? p : Directory.GetCurrentDirectory());
        var temp = Path.Combine(Path.GetTempPath(), $"vetoable-upgrade-{Guid.NewGuid():N}.sql");
        try
        {
            using var process = Process.Start(StartInfo(dir, temp))!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(3))) { process.Kill(true); Console.Error.WriteLine("The app did not stop."); return 1; }
            await output;
            if (process.ExitCode != 0 || !File.Exists(temp)) { Console.Error.Write(await errors); return process.ExitCode != 0 ? process.ExitCode : 1; }
            var script = await File.ReadAllTextAsync(temp);
            if (Opt("--output") is { Length: > 0 } file) { await File.WriteAllTextAsync(file, script); Console.WriteLine($"The SQL is in {file}"); }
            else Console.Write(script);
            return 0;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
