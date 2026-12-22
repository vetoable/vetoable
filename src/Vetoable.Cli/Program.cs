using System.Diagnostics;
using Vetoable.Cli;

// vetoable upgrade --script [--project <dir>] [--output <file>]
// Prints the SQL of the pending upgrade of Vetoable's own tables for a DBA. Vetoable changes nothing in this mode, but the
// app's own startup code still runs, as with init (ADR 0025 §6).
// vetoable init [--project <dir>] [--context <DbContext>] [--no-run]
// Writes the one line into the file that registers the DbContext, then starts the app once so it writes suggestions into
// vetoable.suggested.json (the app reads only vetoable.json: nothing is on until a person keeps it). It changes no class of the app: one line in the file that registers the DbContext, and VET010 as a build
// error in the .csproj (ADR 0011 §5, ADR 0018 §8).
if (args.Length > 0 && args[0] == "upgrade") return await Vetoable.Cli.Upgrade.RunAsync(args);
if (args.Length == 0 || args[0] != "init")
{
    Console.WriteLine("usage: vetoable init [--project <dir>] [--context <DbContext>] [--no-run]");
    Console.WriteLine("       vetoable upgrade --script [--project <dir>] [--output <file>]   (starts the app; its own startup code runs)");
    return args.Length == 0 ? 0 : 2;
}
string Opt(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault() ?? "";
var dir = Path.GetFullPath(Opt("--project") is { Length: > 0 } p ? p : Directory.GetCurrentDirectory());
var context = Opt("--context") is { Length: > 0 } c ? c : null;
try
{
    var result = Init.Run(dir, context);
    Console.WriteLine(result.Message);
    if (!args.Contains("--no-run")) return await Init.SuggestAsync(dir);
    return 0;
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine("vetoable init: " + ex.Message);
    return 1;
}

namespace Vetoable.Cli
{
    internal static class Init
    {
        public static ProgramPatcher.Result Run(string dir, string? context)
        {
            // The host's own folder and every project it references (a Clean Architecture app registers its DbContext in
            // Infrastructure, not in the web project that starts it).
            var projectDirs = ProjectDirs(HostDir(dir));
            var files = projectDirs
                .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutput(d, f)))
                .Distinct()
                .Where(f => ProgramPatcher.Contexts(File.ReadAllText(f)).Count > 0 || File.ReadAllText(f).Contains("AddVetoable<"))
                .ToList();
            if (files.Count == 0) throw new InvalidOperationException($"No file in {dir} or the projects it references registers a DbContext (AddDbContext<T>).");
            if (files.Count > 1 && files.Any(f => File.ReadAllText(f).Contains("AddVetoable<")))
                return new("", context ?? "", false, "AddVetoable is already there: nothing to do.");
            if (files.Count > 1) throw new InvalidOperationException("Several files register DbContexts: " + string.Join(", ", files.Select(f => Path.GetRelativePath(dir, f)))
                    + ". Add the line yourself where every environment gets it, after the registrations: services.AddVetoable<YourContext>(); then run init again to write vetoable.json.");
            var file = files[0];
            var original = File.ReadAllBytes(file);
            var result = ProgramPatcher.Patch(File.ReadAllText(file), context);
            // Nothing else in the file changes: keep the byte order mark (Visual Studio writes one) the file had.
            if (result.Changed) File.WriteAllText(file, result.Text, new System.Text.UTF8Encoding(original.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })));
            var csproj = ProjectOf(file) ?? Directory.EnumerateFiles(HostDir(dir), "*.csproj").FirstOrDefault();
            if (csproj is not null && !File.ReadAllText(csproj).Contains("Vetoable.EntityFrameworkCore"))
                Console.WriteLine($"Add the package once: dotnet add {Path.GetRelativePath(Directory.GetCurrentDirectory(), csproj)} package Vetoable.EntityFrameworkCore");
            var vet010 = csproj is not null && Vet010.MakeError(csproj) ? $" {Path.GetFileName(csproj)}: VET010 (a direct sender in an action class) is now a build error." : "";
            return result with { Message = $"{Path.GetRelativePath(dir, file)}: {result.Message}{vet010}" };
        }

        private static bool IsBuildOutput(string root, string file) =>
            Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"); // build output of the app, not the app

        /// <summary>The project folder whose code starts the app: <paramref name="dir"/> when it holds a project, else the one web project below it.</summary>
        internal static string HostDir(string dir)
        {
            if (Directory.EnumerateFiles(dir, "*.csproj").Any()) return dir;
            var webs = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories)
                .Where(f => !IsBuildOutput(dir, f) && File.ReadAllText(f).Contains("Sdk=\"Microsoft.NET.Sdk.Web\"", StringComparison.Ordinal)).ToList();
            if (webs.Count <= 1) return webs.Count == 1 ? Path.GetDirectoryName(webs[0])! : dir; // none: the folder itself (its .cs files are read; running it says what is missing)
            throw new InvalidOperationException("Several web projects in " + dir + ": pass --project <the one that starts your app>: " + string.Join(", ", webs.Select(w => Path.GetRelativePath(dir, w))));
        }

        /// <summary>The folder of the project and of every project it references, directly or not.</summary>
        internal static IReadOnlyList<string> ProjectDirs(string hostDir)
        {
            var boundary = AppRoot(hostDir);
            var seen = new List<string> { hostDir };
            for (var i = 0; i < seen.Count; i++)
                foreach (var csproj in Directory.EnumerateFiles(seen[i], "*.csproj"))
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(csproj), "<ProjectReference\\s+Include=\"(?<p>[^\"]+)\""))
                    {
                        var referenced = Path.GetFullPath(Path.Combine(seen[i], m.Groups["p"].Value.Replace('\\', Path.DirectorySeparatorChar)));
                        if (File.Exists(referenced) && Path.GetDirectoryName(referenced) is { } folder && !seen.Contains(folder) && IsUnder(boundary, folder)) seen.Add(folder);
                    }
            return seen;
        }

        /// <summary>
        /// Where the app ends: the nearest folder above the host with a solution file or a git repository, else the host itself. A
        /// project reference that leaves it (a shared library, a package built from source) is not the app and is never edited.
        /// </summary>
        private static string AppRoot(string hostDir)
        {
            for (var d = hostDir; d is not null; d = Path.GetDirectoryName(d))
                if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git"))
                    || new[] { "*.sln", "*.slnx", "*.slnf" }.Any(pattern => Directory.EnumerateFiles(d, pattern).Any())) return d;
            return hostDir;
        }

        private static bool IsUnder(string root, string folder) =>
            Path.GetRelativePath(root, folder) is var relative && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);

        /// <summary>The project file next to the file or above it.</summary>
        private static string? ProjectOf(string file)
        {
            for (var d = Path.GetDirectoryName(file); d is not null; d = Path.GetDirectoryName(d))
                if (Directory.EnumerateFiles(d, "*.csproj").FirstOrDefault() is { } csproj) return csproj;
            return null;
        }

        /// <summary>The app's line when its model gave nothing new (VetoableInit.NothingNew in the library).</summary>
        internal const string NothingNew = "vetoable: nothing new to suggest";

        // What init says about the suggestions; the README quotes these lines (InitTests keeps the two the same).
        internal const string NothingIsOn = "Nothing in it is on: your app reads only vetoable.json.";
        internal const string KeepByRename = "Rename it to vetoable.json to keep them all, or copy only what you keep.";
        internal const string KeepByCopy = "Copy what you keep into vetoable.json.";
        internal const string NothingNewLine = "Nothing new to suggest: no field name in your model looks personal, secret or set by the app, or vetoable.json covers them already.";

        /// <summary>
        /// Starts the app once with VETOABLE_INIT: it writes vetoable.suggested.json next to vetoable.json and stops itself. The
        /// app reads only vetoable.json, so nothing is on until the person keeps it there (ADR 0011 §5).
        /// </summary>
        public static async Task<int> SuggestAsync(string dir)
        {
            dir = HostDir(dir); // from a solution folder: the one web project
            var json = Path.Combine(dir, "vetoable.json");
            var suggested = Path.ChangeExtension(json, ".suggested.json");
            DateTime? stamp = File.Exists(suggested) ? File.GetLastWriteTimeUtc(suggested) : null;
            // --no-launch-profile: launchSettings.json would pick the port (https://localhost:5001) and the environment; the app only starts to write and stop.
            var psi = new ProcessStartInfo("dotnet", ["run", "--no-launch-profile", "--project", dir]) { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.Environment["VETOABLE_INIT"] = json;
            psi.Environment["DOTNET_ENVIRONMENT"] = psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development"; // the app honours VETOABLE_INIT only there
            psi.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0"; // any free port: the app only starts to write and stop
            // dotnet run leaves build servers behind (MSBuild node reuse, the shared compiler). On Windows they inherit our
            // pipes and keep them open after dotnet has exited, so reading to the end never returned and init hung. Do not
            // start them, and never wait on the pipes longer than a moment after the exit.
            psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            psi.Environment["UseSharedCompilation"] = "false";
            psi.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            psi.Environment["UseRazorBuildServer"] = "false";
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(3))) { process.Kill(true); Console.Error.WriteLine("The app did not stop."); return 1; }
            await Task.WhenAny(Task.WhenAll(output, errors), Task.Delay(TimeSpan.FromSeconds(30)));
            var read = output.IsCompletedSuccessfully && errors.IsCompletedSuccessfully;
            // The app's own log (every SQL command, the provider's warnings) is noise when it worked: show it only when it did not.
            if (process.ExitCode != 0)
            {
                if (read) { Console.Error.Write(output.Result); Console.Error.Write(errors.Result); }
                else Console.Error.WriteLine("The app's output could not be read (a build process still holds it).");
                Console.Error.WriteLine("Your app was started once (in Development) so that init could read your model, and it stopped with an error. Fix that first; init changes nothing more.");
                return process.ExitCode;
            }
            Console.WriteLine("Your app was started once (in Development, so its own start-up code ran) to read your model, and stopped.");
            if (File.Exists(suggested) && File.GetLastWriteTimeUtc(suggested) != stamp)
            {
                Console.WriteLine($"Suggestions: {suggested}. {NothingIsOn} " + (File.Exists(json) ? KeepByCopy : KeepByRename));
                return 0;
            }
            if (read && output.Result.Contains(NothingNew, StringComparison.Ordinal))
            {
                Console.WriteLine(NothingNewLine);
                return 0;
            }
            Console.WriteLine("The app wrote no suggestions.");
            return read ? 1 : 0; // its output could not be read: it may have had nothing new to say
        }
    }

    /// <summary>
    /// ADR 0018 §8: VET010 warns about a direct sender (SMTP, sockets, queues, HTTP writes) in an action class; init makes it a
    /// build error for the app. It fires only in action classes and the classes they take, so the error stays there.
    /// </summary>
    internal static class Vet010
    {
        public static bool MakeError(string csproj)
        {
            var text = File.ReadAllText(csproj);
            if (text.Contains("VET010", StringComparison.Ordinal)) return false;
            var at = text.LastIndexOf("</Project>", StringComparison.Ordinal);
            if (at < 0) return false;
            // The block goes after the last element, in the file's own line ending (a .csproj made on Windows has CRLF); what
            // stood between that element and </Project> (the template's blank line) stays where it was.
            var head = text[..at].TrimEnd();
            var before = text[head.Length..at];
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
            string[] block = ["  <PropertyGroup>", "    <!-- Vetoable: an action sends only through the outbox (ADR 0018) -->", "    <WarningsAsErrors>$(WarningsAsErrors);VET010</WarningsAsErrors>", "  </PropertyGroup>"];
            File.WriteAllText(csproj, head + newline + string.Join(newline, block) + (before.Contains('\n') ? before : newline) + text[at..]);
            return true;
        }
    }
}
