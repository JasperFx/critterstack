using JasperFx.CommandLine;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Observations;
using CritterStack.Hosting.Service;
using CritterStack.Hosting.Setup;
using CritterStack.ModelImport;

namespace CritterStack.Hosting;

/// <summary>
/// <c>critterstack help</c> and <c>critterstack --help</c>: critterstack's own commands, answered before any host is built.
/// </summary>
/// <remarks>
/// The program is a JasperFx and Wolverine host, so JasperFx's own <c>help</c> lists the 27 or so commands it carries
/// (<c>db-apply</c>, <c>resources</c>, <c>projections</c> …), which act on critterstack's own store and which nobody using
/// critterstack needs, and none of the commands <c>Program.cs</c> answers before the host. <c>--help</c> was worse: a
/// leading option starts the server. This lists critterstack's commands, says how to reach the host's, and leaves them
/// working: <c>critterstack help host</c> is JasperFx's list, and <c>critterstack help &lt;host command&gt;</c> its usage.
/// <c>docs/reference/cli.md</c> is the same list for a reader (<c>CliHelpTests</c> keeps the two together).
/// </remarks>
public static class CliHelp
{
    /// <summary>One of critterstack's own commands: its name as typed, what it does, and its usage.</summary>
    /// <param name="Usage">The command's usage text, or null for a JasperFx command (<paramref name="Command"/>), whose
    /// flags JasperFx describes.</param>
    public sealed record CliCommand(string Name, string Summary, string? Usage = null, Type? Command = null);

    /// <summary>The usage of a bare <c>critterstack</c>, which is the server.</summary>
    public const string ServerUsage = """
        usage: critterstack [run]
          Serves the web UI, the API, MCP and the run console on http://localhost:5525 (ASPNETCORE_URLS moves it).
        """;

    /// <summary>critterstack's commands, in the groups <c>help</c> prints them in.</summary>
    public static readonly IReadOnlyList<(string Heading, IReadOnlyList<CliCommand> Commands)> Groups =
    [
        ("The server", [
            new("run", "Start the server (a bare `critterstack` does the same): the web UI, API, MCP and run console on 5525", ServerUsage),
            new("setup", "Wire this machine and the repository you are in: the MCP server in .mcp.json, the session hooks", Command: typeof(SetupCommand)),
            new("service", "Keep the server running at login: install, uninstall or status", ServiceCommand.Usage),
            new("db-compact", "Compact the store's observation streams and give the space back (with the server stopped)", Command: typeof(DbCompactCommand)),
        ]),
        ("Clients of the running server (--url, else CRITTERSTACK_URL, else http://localhost:5525)", [
            new("plan", "List, create, import, export and edit plans", PlanCommand.Usage),
            new("gate exec", "Run one command as a gate step and record its result on the plan", GateExec.Usage),
            new("gate run", "Run a gate's declared steps", GateRunCommand.Usage),
            new("progress", "Report a script's named steps (never fails the script)", ProgressCommand.Usage),
            new("lock", "Take, release, renew, read or wait on the machine lock; hold it while a command runs", LockCommand.Usage),
            new("events", "Read the supervisor event stream, or wait on it", EventsCommand.Usage),
            new("mcp", "List the MCP tools, or call one", McpCommand.Usage),
            new("voice", "Switch the machine's spoken updates on, off or mute", VoiceCommand.Usage),
            new("warnings push", "Hand critterstack a scaffold's or an import's --json warnings", WarningsPush.Usage),
        ]),
        ("The Event Model", [
            new("import-event-model", "Turn a board export into C# stubs and an EventModelDefinition", Command: typeof(ImportEventModelCommand)),
            new("model import", "Import a board into an application, then run its write-specs and scaffold", Command: typeof(ModelCommand)),
            new("model plan", "Make or update a plan from the Event Model the server holds", Command: typeof(ModelCommand)),
        ]),
    ];

    /// <summary>Every one of critterstack's own commands.</summary>
    public static IEnumerable<CliCommand> Commands => Groups.SelectMany(g => g.Commands);

    private static readonly string[] HelpWords = ["help", "--help", "-h", "-?", "?"];
    private static readonly string[] HelpFlags = ["--help", "-h", "-?"];

    // A command group named alone: `gate`, `warnings`, `model` each need a verb.
    private static readonly string[] Groupings = ["gate", "warnings", "model"];

    /// <summary>
    /// Whether <paramref name="args"/> ask for critterstack's help, answered here before any host: <c>help</c>,
    /// <c>--help</c>, <c>-h</c>, <c>help &lt;critterstack command&gt;</c>, one of critterstack's commands with nothing after it
    /// but <c>--help</c> or <c>-h</c>, or a command group named with no verb. <c>help host</c> and
    /// <c>help &lt;host command&gt;</c> are not: JasperFx answers those (<see cref="ListsHostCommands"/>).
    /// </summary>
    public static bool Matches(string[] args) => args switch
    {
        [var only] => HelpWords.Contains(only) || Groupings.Contains(only),
        ["help", .. var named] => Find(named) is not null,
        [.. var named, var flag] when HelpFlags.Contains(flag) && named.Length is 1 or 2 => Find(named) is not null,
        _ => false,
    };

    /// <summary><c>critterstack help host</c>: JasperFx's own list of every command the host carries.</summary>
    public static bool ListsHostCommands(string[] args) => args is ["help", "host"];

    /// <summary>What <c>critterstack help host</c> says before JasperFx's list.</summary>
    public const string HostCommandsNote =
        "Every command critterstack carries as a JasperFx and Wolverine host, its own among them. The host's commands act on " +
        "critterstack's own store, and nobody using critterstack needs them. `critterstack help` lists critterstack's own.";

    /// <summary>The command <paramref name="named"/> names (<c>plan</c>, <c>gate exec</c>, <c>gate</c>), or null.</summary>
    public static IReadOnlyList<CliCommand>? Find(IReadOnlyList<string> named)
    {
        var name = string.Join(' ', named.Where(n => !HelpFlags.Contains(n)));
        if (name.Length == 0) return null;
        if (Commands.FirstOrDefault(c => c.Name == name) is { } exact) return [exact];

        // A group: `gate` is gate exec and gate run; `model` names ModelCommand once.
        var grouped = Commands.Where(c => c.Name.StartsWith(name + " ", StringComparison.Ordinal)).ToList();
        if (grouped.Count == 0) return null;
        return grouped.DistinctBy(c => c.Command ?? (object)c.Name).ToList();
    }

    public static Task<int> RunAsync(string[] args) => Task.FromResult(Run(args, Console.Out, Console.Error));

    /// <summary>Answer a help request: 0 when asked for, 2 (with the usage on <paramref name="log"/>) for a group named with no verb.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter log)
    {
        switch (args)
        {
            case [var only] when HelpWords.Contains(only):
                WriteList(output);
                return 0;

            case [var group] when Groupings.Contains(group):
                log.WriteLine($"critterstack {group}: name a verb");
                WriteUsages(Find([group])!, log);
                return 2;

            case ["help", .. var named]:
                WriteUsages(Find(named)!, output);
                return 0;

            default:
                WriteUsages(Find(args)!, output);
                return 0;
        }
    }

    /// <summary>The list <c>critterstack help</c> prints.</summary>
    public static void WriteList(TextWriter output)
    {
        output.WriteLine("critterstack: coordinate the AI agents working across your repositories.");
        output.WriteLine();

        var width = Commands.Max(c => c.Name.Length) + 2;
        foreach (var (heading, commands) in Groups)
        {
            output.WriteLine(heading);
            foreach (var command in commands) output.WriteLine($"  {command.Name.PadRight(width)}{command.Summary}");
            output.WriteLine();
        }

        output.WriteLine("`critterstack help <command>` (or `<command> --help`) shows a command's usage.");
        output.WriteLine();
        output.WriteLine("critterstack is also a JasperFx and Wolverine host, so it carries their commands too (db-apply, resources,");
        output.WriteLine("codegen, describe and others). They act on critterstack's own store, and nobody using critterstack needs them:");
        output.WriteLine("`critterstack help host` lists them.");
        output.WriteLine();
        output.WriteLine($"Docs: {AboutEndpoints.Docs}/reference/cli");
    }

    private static void WriteUsages(IReadOnlyList<CliCommand> commands, TextWriter output)
    {
        foreach (var command in commands)
        {
            if (command.Usage is { } usage)
            {
                output.WriteLine(usage.TrimEnd());
            }
            else if (command.Command is { } type)
            {
                // JasperFx writes its usage tree to the console itself.
                output.Flush();
                ((IJasperFxCommand)Activator.CreateInstance(type)!).Usages.WriteUsages("critterstack");
            }
        }
    }
}
