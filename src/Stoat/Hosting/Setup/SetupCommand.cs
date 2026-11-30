using System.Net.Http.Json;
using System.Reflection;
using JasperFx.CommandLine;
using Stoat.Hosting;
using Stoat.Coordination.Sessions;

namespace Stoat.Hosting.Setup;

public class SetupInput
{
    [Description("Print what setup would change, and write nothing")]
    public bool DryRunFlag { get; set; }

    [Description("Remove exactly what setup added: its hooks in settings.json and its server in every .mcp.json it wrote")]
    public bool UninstallFlag { get; set; }

    [Description("The repository whose .mcp.json gets the critterstack server; defaults to the git root above the current folder")]
    public string? RepoFlag { get; set; }

    [Description("Wire the machine only (its NuGet feeds and the session hooks), and leave every .mcp.json alone")]
    public bool NoRepoFlag { get; set; }

    [Description("Claude Code's config folder; defaults to CLAUDE_CONFIG_DIR, else ~/.claude")]
    public string? ClaudeDirFlag { get; set; }

    [Description("critterstack's address, for the MCP entry, the journal hooks and the server check; default http://localhost:5525")]
    public string UrlFlag { get; set; } = StoatHostUrls.Coordination;
}

/// <summary>
/// <c>critterstack setup</c>: after <c>dotnet tool install -g critterstack</c>, one command wires a machine and a
/// repository. The critterstack MCP server goes into the repository's <c>.mcp.json</c>, the session hooks into Claude Code's
/// <c>settings.json</c> (see <see cref="ClaudeSetup"/>), and then it says whether a server answers and what to do next.
/// </summary>
/// <remarks>
/// It never starts a server. Starting one is a person's choice of where it runs, and the hooks
/// are quiet while none answers (each is a <c>curl … || true</c> or a file write).
/// </remarks>
[Description("Wire this machine and repository for critterstack: the MCP server in .mcp.json and the session hooks in Claude Code's settings (--dry-run, --uninstall)", Name = "setup")]
public class SetupCommand : JasperFxAsyncCommand<SetupInput>
{
    public SetupCommand()
    {
        Usage("Wire this machine, and the repository you are in");
    }

    public override async Task<bool> Execute(SetupInput input)
    {
        var claudeRoot = input.ClaudeDirFlag
                         ?? Environment.GetEnvironmentVariable(ClaudeFileSessionSource.ConfigDirVariable)
                         ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        var repository = input.NoRepoFlag || input.UninstallFlag
            ? null
            : input.RepoFlag is { } repo ? Path.GetFullPath(repo) : ClaudeSetup.FindRepositoryRoot(Directory.GetCurrentDirectory());

        var options = new SetupOptions(
            Path.GetFullPath(claudeRoot), repository, input.UrlFlag.TrimEnd('/'),
            input.DryRunFlag, input.UninstallFlag, ToolVersion(), DateTimeOffset.Now);

        var output = System.Console.Out;
        output.WriteLine($"critterstack setup {options.Version} (preview){(options.DryRun ? " — dry run" : "")}");
        output.WriteLine();

        var report = ClaudeSetup.Run(options);
        if (options.Uninstall) NuGetSetup.Uninstall(options, report);
        PrintChanges(report, options, output);

        if (!options.Uninstall && repository is null && !input.NoRepoFlag)
        {
            output.WriteLine("No repository here (no .git above this folder), so no .mcp.json was written. Run setup from your repository, or pass --repo <folder>.");
            output.WriteLine();
        }

        if (!options.Uninstall)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var probe = await ProbeAsync(http, options.CoordinationUrl);
            PrintServer(probe, output);
            if (probe.Coordination)
            {
                // The folder feeds the server watches, as NuGet sources on this machine: a local pack restores everywhere here.
                var feeds = new SetupReport();
                NuGetSetup.Install(options, await FeedsAsync(http, options.CoordinationUrl), Coordination.NuGet.NuGetSources.UserConfigPath(), feeds);
                if (feeds.Changed || feeds.Problems.Count > 0 || feeds.Notes.Count > 0) PrintChanges(feeds, options, output);
                report.Problems.AddRange(feeds.Problems);
                PrintSkills(await PlanSkillsAsync(http, options.CoordinationUrl), options.ClaudeRoot, output);
            }
            PrintNext(probe, options, output);
        }

        return report.Problems.Count == 0;
    }

    public static string ToolVersion()
    {
        var assembly = typeof(SetupCommand).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        // The SDK appends "+{commit}" to the informational version; the commit is not the release.
        return informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    /// <summary>The skills this server's plans use. Empty when it won't say: a check for setup, never a reason to fail.</summary>
    public static async Task<IReadOnlyList<string>> PlanSkillsAsync(HttpClient http, string coordinationUrl)
    {
        try
        {
            return await http.GetFromJsonAsync<List<string>>(coordinationUrl.TrimEnd('/') + "/api/plans/skills") ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>The folder feeds the server watches; none when it cannot say.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> FeedsAsync(HttpClient http, string coordinationUrl)
    {
        try
        {
            return await http.GetFromJsonAsync<Dictionary<string, string>>(coordinationUrl.TrimEnd('/') + "/api/plans/feeds") ?? [];
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    /// <summary>Says which skills the plans here use and this machine lacks: a worker is only told about the ones it can load.</summary>
    public static void PrintSkills(IReadOnlyList<string> skills, string claudeRoot, TextWriter output)
    {
        if (skills.Count == 0) return;

        var (_, missing) = Stoat.Coordination.Plans.WorkerSkills.Installed(skills, x => Directory.Exists(Path.Combine(claudeRoot, "skills", x)));
        output.WriteLine(missing.Count == 0
            ? $"Skills    all {skills.Count} that plans here use are installed"
            : $"Skills    {missing.Count} of {skills.Count} that plans here use not installed: {string.Join(", ", missing)}");
        output.WriteLine();
    }

    public static void PrintChanges(SetupReport report, SetupOptions options, TextWriter output)
    {
        var verb = options.DryRun ? "Would change" : "Changed";
        if (!report.Changed)
        {
            output.WriteLine(options.Uninstall
                ? "Nothing to remove: setup has no record of anything it wrote that is still there."
                : "Nothing to change: everything setup installs is already in place.");
        }

        foreach (var file in report.Changes.GroupBy(c => c.File))
        {
            output.WriteLine($"{verb} {file.Key}");
            foreach (var change in file) output.WriteLine($"  {change.Description}");
        }

        foreach (var backup in report.Backups) output.WriteLine($"Backed up the previous file to {backup}");
        if (report.Changed && !options.DryRun)
        {
            output.WriteLine(options.Uninstall
                ? "Restart Claude Code to drop the hooks and the server it already loaded."
                : $"Recorded what was written in {ClaudeSetup.ManifestPath(options.ClaudeRoot)}, so setup can upgrade it and --uninstall can take it back.");
        }

        foreach (var note in report.Notes) output.WriteLine($"Note: {note}");
        foreach (var problem in report.Problems) output.WriteLine($"Not changed: {problem}");
        if (options.DryRun) output.WriteLine("Dry run: nothing was written.");
        output.WriteLine();
    }

    /// <summary>What answered at critterstack's address: its About route, or, when that did not answer, a run console's
    /// ping (a `bobcat ui` holding the address). Down is not an error for setup.</summary>
    public record ServerProbe(string CoordinationUrl, bool Coordination, bool OtherConsole = false);

    public static async Task<ServerProbe> ProbeAsync(HttpClient http, string coordinationUrl)
    {
        if (await answers(http, coordinationUrl.TrimEnd('/') + "/api/about")) return new ServerProbe(coordinationUrl, true);
        return new ServerProbe(coordinationUrl, false, await answers(http, coordinationUrl.TrimEnd('/') + "/api/ping"));
    }

    private static async Task<bool> answers(HttpClient http, string url)
    {
        try
        {
            using var response = await http.GetAsync(url);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public static void PrintServer(ServerProbe probe, TextWriter output)
    {
        output.WriteLine($"Server    {probe.CoordinationUrl}  {(probe.Coordination ? "answering" : "not answering")}");

        if (!probe.Coordination)
        {
            output.WriteLine();
            if (probe.OtherConsole)
            {
                output.WriteLine($"`bobcat ui` is answering at {probe.CoordinationUrl}, not critterstack. critterstack serves the run console");
                output.WriteLine("itself: stop `bobcat ui`, then start critterstack in its own terminal with:");
            }
            else
            {
                output.WriteLine("critterstack is not running. Start it in its own terminal with:");
            }

            output.WriteLine();
            output.WriteLine("    critterstack");
            output.WriteLine();
            output.WriteLine($"It serves the UI, the API, the MCP endpoint and the run console Bobcat publishers send to on {StoatHostUrls.Coordination}.");
            if (!sameAddress(probe.CoordinationUrl, StoatHostUrls.Coordination))
            {
                output.WriteLine($"This setup points at {probe.CoordinationUrl}, so start it there with ASPNETCORE_URLS, and name it in");
                output.WriteLine($"BOBCAT_MONITOR_URL for runs to reach it. See {AboutEndpoints.Docs}/guide/configuration#ports");
            }
            output.WriteLine("Until it answers, the hooks are quiet (each one fails at once and says nothing) and the MCP server shows as failed in Claude Code.");
        }

        output.WriteLine();
    }

    private static bool sameAddress(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public static void PrintNext(ServerProbe probe, SetupOptions options, TextWriter output)
    {
        output.WriteLine("Next:");
        var step = 1;
        if (!probe.Coordination) output.WriteLine($"  {step++}. Start the server: critterstack");
        output.WriteLine($"  {step++}. Restart Claude Code in this repository so it reads the new hooks and .mcp.json, and approve the \"{ClaudeSetup.ServerName}\" MCP server when it asks.");
        output.WriteLine($"  {step++}. Open {options.CoordinationUrl} for the ready board, plans, agents and memories.");
        output.WriteLine($"  {step}. Point your agent at a plan: {AboutEndpoints.Docs}/guide/first-agent");
        output.WriteLine();
        output.WriteLine("Run setup again after an upgrade; it changes only what it wrote. critterstack setup --uninstall takes it back out.");
    }
}
