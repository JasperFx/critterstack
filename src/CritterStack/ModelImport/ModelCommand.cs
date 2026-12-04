using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JasperFx.CommandLine;

namespace CritterStack.ModelImport;

/// <summary>
/// The flags of <c>critterstack model import</c>: every flag <c>import-event-model</c> takes, plus the application project and
/// the two <c>write-specs</c> choices the import does not make. The import's flags are handed to <c>write-specs</c> as they
/// were given, since it re-reads the board to place each example and must segment it the same way.
/// </summary>
public class ModelInput : ImportEventModelInput
{
    // A string, not an enum: the generated parser reads an enum case-sensitively, so `model import` would have to be
    // spelled `model Import`.
    [Description("What to do: import (the loop), or plan (a plan from the Event Model the server holds)")]
    public string Action { get; set; } = string.Empty;

    [Description("The application project, a directory or its .csproj: the import writes into its directory unless --out says otherwise, and write-specs and scaffold run as `dotnet run --project <project> -- …`")]
    [FlagAlias("project", 'p')]
    public string? ProjectFlag { get; set; }

    [Description("Passed to write-specs: the application's event store (marten, polecat or fisher), which decides how the spec project's test host runs the async daemon")]
    [FlagAlias("store", true)]
    public string? StoreFlag { get; set; }

    [Description("Passed to write-specs: how a command example's act is written (board, http or message)")]
    [FlagAlias("acts", true)]
    public string? ActsFlag { get; set; }

    [Description("import: print the three steps this would run, and run none of them. plan: print what would change and the plan's YAML, and import nothing")]
    [FlagAlias("dry-run", true)]
    public bool DryRunFlag { get; set; }

    [Description("plan: the plan's slug; the model's name in kebab case when left out")]
    [FlagAlias("slug", true)]
    public string? SlugFlag { get; set; }

    [Description("plan: the plan's title; a stored plan keeps its own when left out")]
    [FlagAlias("title", true)]
    public string? TitleFlag { get; set; }

    [Description("plan: the integration branch; the slug for a new plan, a stored plan's own otherwise")]
    [FlagAlias("branch", true)]
    public string? BranchFlag { get; set; }

    [Description("plan: what each test-run gate covers: auto (module when the slices name one, else chapter), module or chapter")]
    [FlagAlias("gates", true)]
    public string? GatesFlag { get; set; }

    [Description("plan: the application's owner/name, written on each gate; the repository the model was pushed from when left out")]
    [FlagAlias("repo", true)]
    public string? RepoFlag { get; set; }

    [Description("plan: who is making the plan; your user name when left out")]
    [FlagAlias("by", true)]
    public string? ByFlag { get; set; }

    [Description("plan: make a node for every slice, the ones only derived from code (GET routes, snapshots, trigger events) that bind no specification included; left out by default")]
    [FlagAlias("include-derived", true)]
    public bool IncludeDerivedFlag { get; set; }
}

/// <summary>
/// <c>critterstack model import &lt;board&gt; --project &lt;app&gt;</c>: the Event Model loop from one place (critterstack#6).
/// The board is imported into the application (<see cref="BoardImport"/>, in this process), then the application's own
/// <c>write-specs</c> writes a spec per board example, then its own <c>scaffold</c> writes the handlers the model declares
/// and the code lacks. Those two run as child processes, <c>dotnet run --project &lt;app&gt; -- write-specs …</c> and
/// <c>-- scaffold</c>, because they read the application: critterstack references no Wolverine to run them.
/// </summary>
/// <remarks>
/// It stops at the first step that fails, with that step's exit code and output. It runs exactly what the person typed
/// and starts nothing else: no agent session, no claim, no server (the rule of thumb on critterstack#1).
/// </remarks>
[Description("The Event Model from one place: import a board into an application, then its write-specs and scaffold (model import <board> --project <app>); or make a plan from the model (model plan)", Name = "model")]
public class ModelCommand : JasperFxAsyncCommand<ModelInput>
{
    public ModelCommand()
    {
        Usage("Import a board into an application, then run its write-specs and scaffold; or make a plan from a model file").Arguments(x => x.Action, x => x.FilePath);
        Usage("Make or update a plan from the Event Model the server holds (model plan)").Arguments(x => x.Action);
    }

    /// <summary>The exit code of the last run, which <see cref="RunAsync"/> returns in place of JasperFx's 0 or 1.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>The verbs <c>critterstack model</c> answers.</summary>
    public const string ImportAction = "import";

    /// <summary><c>critterstack model plan</c>: a plan from the Event Model (critterstack#7).</summary>
    public const string PlanAction = "plan";

    public override async Task<bool> Execute(ModelInput input)
    {
        if (string.Equals(input.Action, PlanAction, StringComparison.OrdinalIgnoreCase))
        {
            ExitCode = await ModelPlan.RunAsync(input, null, System.Console.Out, System.Console.Error, Environment.GetEnvironmentVariable);
            return ExitCode == 0;
        }

        if (!string.Equals(input.Action, ImportAction, StringComparison.OrdinalIgnoreCase))
        {
            await System.Console.Error.WriteLineAsync($"critterstack model: '{input.Action}' is not a verb it knows; it has `model import <board> --project <app>` and `model plan`");
            ExitCode = 2;
            return false;
        }

        if (string.IsNullOrEmpty(input.FilePath))
        {
            await System.Console.Error.WriteLineAsync("critterstack model import: name the board, `model import <board> --project <app>`");
            ExitCode = 1;
            return false;
        }

        ExitCode = await ModelLoop.RunAsync(input, ModelLoop.RunChildAsync, System.Console.Out, System.Console.Error);
        return ExitCode == 0;
    }

    /// <summary>
    /// The entry point <c>Program.cs</c> calls, before any host is built: JasperFx parses the flags (and answers a bad
    /// command line with its usage), and the exit code is the failing step's, not only 0 or 1.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var creator = new CapturingCreator();
        var executor = CommandExecutor.For(x => x.RegisterCommand<ModelCommand>(), creator);
        var code = await executor.ExecuteAsync(args);
        return creator.Command?.ExitCode ?? code;
    }

    /// <summary>Hands JasperFx the command and keeps it, so its exit code can be read after the run.</summary>
    private sealed class CapturingCreator : ICommandCreator
    {
        public ModelCommand? Command { get; private set; }

        public IJasperFxCommand CreateCommand(Type commandType)
        {
            var command = (IJasperFxCommand)Activator.CreateInstance(commandType)!;
            if (command is ModelCommand model) Command = model;
            return command;
        }

        public object CreateModel(Type modelType) => Activator.CreateInstance(modelType)!;
    }
}

/// <summary>One child process the loop runs: <c>dotnet</c> and its arguments, in a working directory.</summary>
public record ChildCommand(string Step, string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    /// <summary>The command as a person would type it, each argument quoted when it needs it.</summary>
    public string Display => string.Join(' ', new[] { FileName }.Concat(Arguments).Select(quote));

    private static string quote(string argument)
        => argument.Length > 0 && argument.All(x => char.IsLetterOrDigit(x) || "-_./=:@+,".Contains(x))
            ? argument
            : "'" + argument.Replace("'", "'\\''") + "'";
}

/// <summary>What a child process did. <paramref name="Output"/> and <paramref name="Error"/> are what it printed when captured
/// (with <c>--json</c>), and null when it printed straight to the terminal.</summary>
public record ChildResult(int ExitCode, string? Output, string? Error);

/// <summary>Runs one child process; <c>capture</c> keeps its output rather than letting it reach the terminal.</summary>
public delegate Task<ChildResult> ChildRunner(ChildCommand command, bool capture, CancellationToken token);

/// <summary>The loop behind <see cref="ModelCommand"/>, apart from the console and the processes so a test can drive it.</summary>
public static class ModelLoop
{
    public const string ImportStep = "import";
    public const string WriteSpecsStep = "write-specs";
    public const string ScaffoldStep = "scaffold";

    /// <summary>Run the loop: 0 when every step passed, else the first failing step's exit code (1 for the import, or for a
    /// command line naming no project).</summary>
    public static async Task<int> RunAsync(ModelInput input, ChildRunner runner, TextWriter output, TextWriter error,
        CancellationToken token = default)
    {
        if (input.ProjectFlag is not { Length: > 0 })
        {
            await error.WriteLineAsync("critterstack model import: --project <app> names the application project the board is imported into, and where write-specs and scaffold run");
            return 1;
        }

        var import = ImportFor(input);
        var children = ChildrenFor(input, Directory.GetCurrentDirectory());

        if (input.DryRunFlag)
        {
            if (input.JsonFlag)
            {
                var plan = new JsonObject
                {
                    ["dryRun"] = true,
                    ["steps"] = new JsonArray(
                        new[] { step(ImportStep, ImportDisplay(import)) }
                            .Concat(children.Select(x => step(x.Step, x.Display))).ToArray<JsonNode?>())
                };
                await output.WriteLineAsync(plan.ToJsonString(Indented));
            }
            else
            {
                await output.WriteLineAsync("critterstack model import — dry run, nothing runs:");
                await output.WriteLineAsync($"  1. {ImportDisplay(import)}");
                for (var i = 0; i < children.Count; i++) await output.WriteLineAsync($"  {i + 2}. {children[i].Display}");
            }

            return 0;
        }

        var steps = new JsonArray();

        // 1. The import, in this process. Its JSON is captured for the loop's own JSON; its text goes to the terminal.
        var importOutput = input.JsonFlag ? new StringWriter() : output;
        if (!input.JsonFlag) await output.WriteLineAsync($"==> 1/3 {ImportDisplay(import)}");
        var imported = await BoardImport.RunAsync(import, importOutput, error);
        if (input.JsonFlag) steps.Add(stepResult(ImportStep, ImportDisplay(import), imported.Succeeded ? 0 : 1, importOutput.ToString(), null));

        if (!imported.Succeeded)
        {
            return await finish(input, output, error, steps, ImportStep, 1);
        }

        // 2 and 3. The application's own commands, as child processes, stopping at the first that fails
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (!input.JsonFlag)
            {
                await output.WriteLineAsync();
                await output.WriteLineAsync($"==> {i + 2}/3 {child.Display}");
            }

            ChildResult result;
            try
            {
                result = await runner(child, input.JsonFlag, token);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                await error.WriteLineAsync($"critterstack model import: could not start `{child.Display}`: {e.Message}");
                result = new ChildResult(127, null, e.Message);
            }

            if (input.JsonFlag) steps.Add(stepResult(child.Step, child.Display, result.ExitCode, result.Output, result.Error));

            if (result.ExitCode != 0) return await finish(input, output, error, steps, child.Step, result.ExitCode);
        }

        return await finish(input, output, error, steps, null, 0);
    }

    /// <summary>The import's own input: the loop's flags, with <c>--out</c> defaulting to the project's directory.</summary>
    public static ImportEventModelInput ImportFor(ModelInput input) => new()
    {
        FilePath = input.FilePath,
        ModelFlag = input.ModelFlag,
        NamespaceFlag = input.NamespaceFlag,
        OutFlag = input.OutFlag ?? ProjectDirectoryOf(input.ProjectFlag!),
        SingleDefinitionFlag = input.SingleDefinitionFlag,
        StrongTypedIdsFlag = input.StrongTypedIdsFlag,
        AggregateFlag = input.AggregateFlag,
        StartsStreamFlag = input.StartsStreamFlag,
        ChapterFlag = input.ChapterFlag,
        JsonFlag = input.JsonFlag,
        ForceFlag = input.ForceFlag,
        UrlFlag = input.UrlFlag,
        SourceFlag = input.SourceFlag
    };

    /// <summary>The project's directory: the project itself when it is one, else the directory holding the .csproj named.</summary>
    public static string ProjectDirectoryOf(string project)
    {
        var full = Path.GetFullPath(project);
        return Directory.Exists(full) || !full.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.GetDirectoryName(full)!;
    }

    /// <summary>
    /// <c>write-specs</c> and <c>scaffold</c>, as <c>dotnet run --project &lt;app&gt; -- …</c>. <c>write-specs</c> takes the board
    /// and the import's own flags as given (it defaults the model, namespace and output the same way), plus <c>--store</c> and
    /// <c>--acts</c>; <c>--json</c> is handed to both when the loop was asked for it.
    /// </summary>
    public static IReadOnlyList<ChildCommand> ChildrenFor(ModelInput input, string workingDirectory)
    {
        var import = ImportFor(input);
        var run = new List<string> { "run", "--project", input.ProjectFlag!, "--" };

        var writeSpecs = new List<string>(run) { "write-specs", Path.GetFullPath(input.FilePath) };
        if (input.ModelFlag is { } model) writeSpecs.AddRange(["--model", model]);
        if (input.NamespaceFlag is { } ns) writeSpecs.AddRange(["--namespace", ns]);
        writeSpecs.AddRange(["--out", import.OutFlag!]);
        if (input.ChapterFlag.Count > 0) writeSpecs.AddRange(["--chapter", .. input.ChapterFlag]);
        if (input.AggregateFlag.Count > 0) writeSpecs.AddRange(["--aggregate", .. input.AggregateFlag]);
        if (input.StartsStreamFlag.Count > 0) writeSpecs.AddRange(["--starts-stream", .. input.StartsStreamFlag]);
        if (input.SingleDefinitionFlag) writeSpecs.Add("--single-definition");
        if (input.StrongTypedIdsFlag) writeSpecs.Add("--strong-typed-ids");
        if (input.StoreFlag is { } store) writeSpecs.AddRange(["--store", store]);
        if (input.ActsFlag is { } acts) writeSpecs.AddRange(["--acts", acts]);
        if (input.ForceFlag) writeSpecs.Add("--force");
        if (input.JsonFlag) writeSpecs.Add("--json");

        var scaffold = new List<string>(run) { "scaffold" };
        if (input.JsonFlag) scaffold.Add("--json");

        return
        [
            new ChildCommand(WriteSpecsStep, "dotnet", writeSpecs, workingDirectory),
            new ChildCommand(ScaffoldStep, "dotnet", scaffold, workingDirectory)
        ];
    }

    /// <summary>The import step as the equivalent <c>critterstack import-event-model</c> command line.</summary>
    public static string ImportDisplay(ImportEventModelInput import)
    {
        var arguments = new List<string> { "import-event-model", import.FilePath };
        if (import.ModelFlag is { } model) arguments.AddRange(["--model", model]);
        if (import.NamespaceFlag is { } ns) arguments.AddRange(["--namespace", ns]);
        arguments.AddRange(["--out", import.OutFlag!]);
        if (import.ChapterFlag.Count > 0) arguments.AddRange(["--chapter", .. import.ChapterFlag]);
        if (import.AggregateFlag.Count > 0) arguments.AddRange(["--aggregate", .. import.AggregateFlag]);
        if (import.StartsStreamFlag.Count > 0) arguments.AddRange(["--starts-stream", .. import.StartsStreamFlag]);
        if (import.SingleDefinitionFlag) arguments.Add("--single-definition");
        if (import.StrongTypedIdsFlag) arguments.Add("--strong-typed-ids");
        if (import.ForceFlag) arguments.Add("--force");
        if (import.UrlFlag is { } url) arguments.AddRange(["--url", url]);
        if (import.SourceFlag is { } source) arguments.AddRange(["--source", source]);
        if (import.JsonFlag) arguments.Add("--json");
        return new ChildCommand(ImportStep, "critterstack", arguments, "").Display;
    }

    /// <summary>The real child process: inherits the terminal, or captures both streams with <c>--json</c>.</summary>
    public static async Task<ChildResult> RunChildAsync(ChildCommand command, bool capture, CancellationToken token)
    {
        var start = new ProcessStartInfo(command.FileName)
        {
            WorkingDirectory = command.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture
        };
        foreach (var argument in command.Arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{command.FileName} did not start");
        if (!capture)
        {
            await process.WaitForExitAsync(token);
            return new ChildResult(process.ExitCode, null, null);
        }

        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return new ChildResult(process.ExitCode, await stdout, await stderr);
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static async Task<int> finish(ModelInput input, TextWriter output, TextWriter error, JsonArray steps, string? failed, int code)
    {
        if (input.JsonFlag)
        {
            var body = new JsonObject
            {
                ["exitCode"] = code,
                ["failedStep"] = failed,
                ["steps"] = steps
            };
            await output.WriteLineAsync(body.ToJsonString(Indented));
        }
        else if (failed is not null)
        {
            await error.WriteLineAsync($"critterstack model import: {failed} failed with exit code {code}; the steps after it did not run.");
        }
        else
        {
            await output.WriteLineAsync();
            await output.WriteLineAsync("critterstack model import: import, write-specs and scaffold all passed.");
        }

        return code;
    }

    private static JsonObject step(string name, string command) => new() { ["step"] = name, ["command"] = command };

    /// <summary>A step's JSON: its output parsed when it is the JSON its tool writes, else the text as it came.</summary>
    private static JsonObject stepResult(string name, string command, int exitCode, string? stdout, string? stderr)
    {
        var json = step(name, command);
        json["exitCode"] = exitCode;
        if (stdout is { Length: > 0 }) json["output"] = parsed(stdout) ?? JsonValue.Create(stdout);
        if (stderr is { Length: > 0 }) json["error"] = stderr;
        return json;
    }

    /// <summary>
    /// The JSON a tool wrote. <c>dotnet run</c> may print build lines ahead of it, so failing a whole parse it is read from
    /// the first line that opens an object.
    /// </summary>
    private static JsonNode? parsed(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
        }

        var lines = text.Split('\n');
        var first = Array.FindIndex(lines, x => x.TrimEnd('\r') == "{");
        if (first < 0) return null;

        try
        {
            return JsonNode.Parse(string.Join('\n', lines[first..]));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
