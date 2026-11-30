using System.Net.Http.Json;
using System.Reflection;
using JasperFx.CommandLine;
using Stoat.Console.Hosting;
using Stoat.Coordination.Sessions;

namespace Stoat.Hosting.Setup;

public class SetupInput
{
    [Description("Print what setup would change, and write nothing")]
    public bool DryRunFlag { get; set; }

    [Description("Remove exactly what setup added: its hooks in settings.json and its server in every .mcp.json it wrote")]
    public bool UninstallFlag { get; set; }

    [Description("The repository whose .mcp.json gets the Stoat server; defaults to the git root above the current folder")]
    public string? RepoFlag { get; set; }

    [Description("Wire the machine's hooks only, and leave every .mcp.json alone")]
    public bool NoRepoFlag { get; set; }

    [Description("Claude Code's config folder; defaults to CLAUDE_CONFIG_DIR, else ~/.claude")]
    public string? ClaudeDirFlag { get; set; }

    [Description("Stoat's coordination address, for the MCP entry, the journal hooks and the server check; default http://localhost:5526")]
    public string UrlFlag { get; set; } = StoatHostUrls.Coordination;

    [Description("Stoat's run receiver, for the server check; defaults to STOAT_RUN_RECEIVER_URL, else http://localhost:5527")]
    public string? ReceiverUrlFlag { get; set; }
}

/// <summary>
/// <c>stoat setup</c> (stoat#174): after <c>dotnet tool install -g Stoat</c>, one command wires a machine and a
/// repository. The Stoat MCP server goes into the repository's <c>.mcp.json</c>, the session hooks into Claude Code's
/// <c>settings.json</c> (see <see cref="ClaudeSetup"/>), and then it says whether a server answers and what to do next.
/// </summary>
/// <remarks>
/// It never starts a server. Starting one is a person's choice of where it runs, and the hooks
/// are quiet while none answers (each is a <c>curl … || true</c> or a file write).
/// </remarks>
[Description("Wire this machine and repository for Stoat: the MCP server in .mcp.json and the session hooks in Claude Code's settings (--dry-run, --uninstall)", Name = "setup")]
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
        output.WriteLine($"Stoat setup {options.Version} (preview){(options.DryRun ? " — dry run" : "")}");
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
            var probe = await ProbeAsync(http, options.CoordinationUrl, input.ReceiverUrlFlag ?? RunReceiver.Resolve(Environment.GetEnvironmentVariable));
            PrintServer(probe, output);
            if (probe.Coordination)
            {
                // The folder feeds the server watches, as NuGet sources on this machine (stoat#218): a local pack restores everywhere here.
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

    /// <summary>The skills this server's plans use (stoat#185). Empty when it won't say: a check for setup, never a reason to fail.</summary>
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

    /// <summary>The folder feeds the server watches (stoat#218); none when it cannot say.</summary>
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
        // Without it, macOS credits Stoat's notifications to Script Editor, and a click opens Script Editor rather than the node (stoat#222).
        if (!options.Uninstall && OperatingSystem.IsMacOS() && Coordination.Notifications.TerminalNotifier.Find() is null)
            output.WriteLine($"Note: desktop notifications come from Script Editor until terminal-notifier is installed: {Coordination.Notifications.TerminalNotifier.Install}");
        foreach (var problem in report.Problems) output.WriteLine($"Not changed: {problem}");
        if (options.DryRun) output.WriteLine("Dry run: nothing was written.");
        output.WriteLine();
    }

    /// <summary>What answered: the coordination port's About route and the run receiver's ping. Either may be
    /// down; neither is an error for setup.</summary>
    public record ServerProbe(string CoordinationUrl, string ReceiverUrl, bool Coordination, bool Receiver);

    public static async Task<ServerProbe> ProbeAsync(HttpClient http, string coordinationUrl, string receiverUrl)
    {
        var coordination = false;
        try
        {
            using var response = await http.GetAsync(coordinationUrl.TrimEnd('/') + "/api/about");
            coordination = response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }

        var receiver = false;
        try
        {
            using var response = await http.GetAsync(receiverUrl.TrimEnd('/') + "/api/ping");
            receiver = response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
        }

        return new ServerProbe(coordinationUrl, receiverUrl, coordination, receiver);
    }

    public static void PrintServer(ServerProbe probe, TextWriter output)
    {
        output.WriteLine($"Server    {probe.CoordinationUrl}  {(probe.Coordination ? "answering" : "not answering")}");
        output.WriteLine($"Receiver  {probe.ReceiverUrl}  {(probe.Receiver ? "answering" : "not answering")}");

        if (!probe.Coordination)
        {
            output.WriteLine();
            output.WriteLine("Stoat is not running. Start it in its own terminal with:");
            output.WriteLine();
            output.WriteLine("    stoat");
            output.WriteLine();
            output.WriteLine($"It serves the UI, the API and the MCP endpoint on {StoatHostUrls.Coordination} and receives Bobcat runs on {RunReceiver.DefaultUrl}.");
            if (!sameAddress(probe.CoordinationUrl, StoatHostUrls.Coordination) || !sameAddress(probe.ReceiverUrl, RunReceiver.DefaultUrl))
            {
                output.WriteLine($"This setup points at {probe.CoordinationUrl} (receiver {probe.ReceiverUrl}), so start it there: list both in ASPNETCORE_URLS,");
                output.WriteLine("and set STOAT_RUN_RECEIVER_URL to the receiver's. See https://stoat.jasperfx.net/guide/configuration#ports");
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
        if (!probe.Coordination) output.WriteLine($"  {step++}. Start the server: stoat");
        output.WriteLine($"  {step++}. Restart Claude Code in this repository so it reads the new hooks and .mcp.json, and approve the \"{ClaudeSetup.ServerName}\" MCP server when it asks.");
        output.WriteLine($"  {step++}. Open {options.CoordinationUrl} for the ready board, plans, agents and memories.");
        output.WriteLine($"  {step}. Point your agent at a plan: https://stoat.jasperfx.net/guide/first-agent");
        output.WriteLine();
        output.WriteLine("Run setup again after an upgrade; it changes only what it wrote. stoat setup --uninstall takes it back out.");
    }
}
