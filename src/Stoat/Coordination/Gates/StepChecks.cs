using System.Xml.Linq;
using Stoat.Coordination.Runner;

namespace Stoat.Coordination.Gates;

/// <summary>
/// Is the command a <c>stoat gate exec --step</c> run recorded the one the step declares (stoat#122)?
/// </summary>
/// <remarks>
/// On the serverless-with-outbox run a step declared <c>-f net9.0</c> for a net10.0-only project. Two agents
/// quietly ran <c>-f net10.0</c> under the step and their gates went done; a third refused and gave up. Stoat
/// recorded every command and compared none, so it could not tell the two apart. ⚠️ A run under a different
/// command never passes its step: a person accepts it by editing the step's <c>run:</c> to what ran (a change
/// the Activity shows, by whom), or the declared command is run.
/// </remarks>
public static class GateCommands
{
    /// <summary>True when the declared <c>run:</c> and the recorded command are the same words. Quoting is
    /// the shell's, so the declaration is tokenized the way the shell would; the recorded command is the
    /// argument list <c>gate exec</c> joined with spaces. Nothing declared, or nothing recorded, matches.</summary>
    public static bool Matches(string? declared, string? ran)
    {
        if (string.IsNullOrWhiteSpace(declared) || string.IsNullOrWhiteSpace(ran)) return true;
        return string.Join(' ', AgentArguments.Split(declared, [])) == string.Join(' ', ran.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>What the card and the detail say about a step that ran something else.</summary>
    public static string Mismatch(string step, string declared, string ran)
        => $"step {step} ran a different command than declared — ran `{ran}`, declared `{declared}`: run the declared command, or edit the step to accept what ran";

    /// <summary>The exact command that runs one declared step so its gate sees the result (stoat#157): what the gate
    /// prompt gives an agent, with the step's declared <c>--cwd</c>/<c>--env</c>/<c>--timeout</c> (stoat#154,
    /// <see cref="GateExec.Flags"/>), spelled with the gate named so a person can paste it from anywhere. Null for a
    /// step that declares no command, where only the shape can be given.</summary>
    public static string? Rerun(string correlation, GateStep step)
        => string.IsNullOrWhiteSpace(step.Run)
            ? null
            : $"stoat gate exec {correlation} --step {step.Id}{GateExec.Flags(step.Cwd, step.Env, step.Timeout)} -- {step.Run}";
}

/// <summary>
/// The check a gate step gets when it is written (stoat#122): a <c>dotnet test</c> step's project exists in
/// the plan's checkout, is a test project, and targets the framework the step asks for.
/// </summary>
/// <remarks>
/// <para>
/// A WARNING, never a refusal: the checkout may be behind the branch the work lands on, and authoring is
/// a person's or an agent's word about the plan. Without a checkout to look in nothing is checked at all
/// (<c>no_checkout_never_blocks_authoring</c>).
/// </para>
/// <para>
/// MSBuild is not evaluated. Target frameworks and test markers are read from the project file and the
/// <c>Directory.Build.props</c> files above it; a value built from a property (<c>$(...)</c>) is not
/// second-guessed. Wrong only in the direction of saying nothing.
/// </para>
/// </remarks>
public static class StepChecks
{
    /// <summary>Warnings for every declared step of a gate node, against a checkout. None without one.</summary>
    public static IReadOnlyList<string> For(PlanNode node, string? checkout)
    {
        if (checkout is null || !Directory.Exists(checkout) || node.Kind != PlanNodeKind.TestRunGate) return [];
        return node.Steps.SelectMany(step => ForStep(node.Id, step, checkout)).ToList();
    }

    public static IReadOnlyList<string> ForStep(string nodeId, GateStep step, string checkout)
    {
        if (DotnetTest(step.Run) is not { } test || test.Project is null) return [];

        var where = $"{nodeId}/{step.Id}";
        // The command runs in the step's cwd (stoat#154), so that is where a relative project path starts.
        var project = resolveProject(Path.Combine(checkout, step.Cwd ?? "", test.Project));
        if (project is null) return [$"{where}: '{test.Project}' is not a project in {Path.Combine(checkout, step.Cwd ?? "")}"];

        var warnings = new List<string>();
        var name = Path.GetRelativePath(checkout, project);
        var sources = propertySources(project, checkout);

        if (!sources.Any(isTestProject))
            warnings.Add($"{where}: {name} does not look like a test project (no test framework reference) — `dotnet test` would run nothing");

        if (test.Framework is { } framework && targetFrameworks(sources) is { Count: > 0 } targets && !targets.Contains(framework, StringComparer.OrdinalIgnoreCase))
            warnings.Add($"{where}: {name} targets {string.Join(", ", targets)}, not {framework}");

        return warnings;
    }

    /// <summary>The project and framework of a <c>dotnet test</c> command, or null for any other command.</summary>
    public static (string? Project, string? Framework)? DotnetTest(string? run)
    {
        var tokens = AgentArguments.Split(run, []);
        if (tokens.Count < 2 || tokens[0] != "dotnet" || tokens[1] != "test") return null;

        string? project = null, framework = null;
        for (var i = 2; i < tokens.Count; i++)
        {
            switch (tokens[i])
            {
                case "--project" when i + 1 < tokens.Count: project = tokens[++i]; break;
                case "-f" or "--framework" when i + 1 < tokens.Count: framework = tokens[++i]; break;
                case var value when value.StartsWith("--framework=", StringComparison.Ordinal): framework = value["--framework=".Length..]; break;
                case var positional when project is null && !positional.StartsWith('-')
                                         && (positional.EndsWith("proj", StringComparison.Ordinal) || positional.Contains('/')):
                    project = positional;
                    break;
            }
        }

        return (project, framework);
    }

    /// <summary>A project file, or the one project file in a directory. Null when there is none, or more than one.</summary>
    private static string? resolveProject(string path)
    {
        if (File.Exists(path) && path.EndsWith("proj", StringComparison.OrdinalIgnoreCase)) return path;
        if (!Directory.Exists(path)) return null;

        var projects = Directory.GetFiles(path, "*.*proj");
        return projects.Length == 1 ? projects[0] : null;
    }

    /// <summary>The project file and every Directory.Build.props from its folder up to the checkout's root.</summary>
    private static IReadOnlyList<XDocument> propertySources(string project, string checkout)
    {
        var files = new List<string> { project };
        var root = Path.GetFullPath(checkout);
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(project)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var props = Path.Combine(folder, "Directory.Build.props");
            if (File.Exists(props)) files.Add(props);
            if (string.Equals(folder.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)) break;
        }

        var documents = new List<XDocument>();
        foreach (var file in files)
        {
            try
            {
                documents.Add(XDocument.Load(file));
            }
            catch (Exception e) when (e is System.Xml.XmlException or IOException)
            {
            }
        }

        return documents;
    }

    private static readonly string[] testMarkers =
    [
        "Microsoft.NET.Test.Sdk", "xunit", "NUnit", "MSTest", "TUnit", "Bobcat.Xunit", "Bobcat.TUnit"
    ];

    private static bool isTestProject(XDocument document)
    {
        var elements = document.Descendants().ToList();
        if (elements.Any(x => x.Name.LocalName is "IsTestProject" or "IsTestingPlatformApplication" or "UseMicrosoftTestingPlatformRunner"
                              && x.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)))
            return true;

        return elements.Where(x => x.Name.LocalName == "PackageReference")
            .Select(x => (string?)x.Attribute("Include") ?? "")
            .Any(include => testMarkers.Any(marker => include.StartsWith(marker, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The frameworks the nearest declaration names: the project file's own, else the closest props'.
    /// Empty when the only declaration is built from properties.</summary>
    private static IReadOnlyList<string> targetFrameworks(IReadOnlyList<XDocument> sources)
    {
        foreach (var document in sources)
        {
            var declared = document.Descendants()
                .Where(x => x.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .Select(x => x.Value.Trim())
                .LastOrDefault(x => x.Length > 0);
            if (declared is null) continue;
            if (declared.Contains("$(", StringComparison.Ordinal)) return [];
            return declared.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return [];
    }
}

/// <summary>
/// Where a plan's steps can be checked (stoat#122): the checkout the author named, else a plan runner of
/// this plan on this machine, whose project directory is a checkout of the work. Null when neither, and then
/// nothing is checked.
/// </summary>
public static class PlanCheckouts
{
    public static string? For(string plan, PlanRunners.PlanRunnerRegistry? runners, string? named)
    {
        if (!string.IsNullOrWhiteSpace(named)) return Directory.Exists(named) ? named : null;

        return runners?.All()
            .Where(x => x.Plan == plan && string.Equals(x.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(x.ProjectDir))
            .OrderByDescending(x => x.Connected)
            .ThenByDescending(x => x.RegisteredAt)
            .Select(x => x.ProjectDir)
            .FirstOrDefault();
    }

    /// <summary>The step warnings for what a planning command left in place: one node's, or every gate's.</summary>
    public static IReadOnlyList<string> Warnings(Plans.PlanCommandResult result, string? node, string? checkout)
    {
        if (!result.Succeeded || checkout is null || result.Plan?.ToDocument() is not { } document) return [];
        return document.Nodes.Where(x => node is null || x.Id == node).SelectMany(x => StepChecks.For(x, checkout)).ToList();
    }
}
