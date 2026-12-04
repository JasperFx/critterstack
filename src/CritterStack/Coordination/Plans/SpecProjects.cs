using System.Text.RegularExpressions;
using System.Xml.Linq;
using Bobcat.Ui.EventModel;
using CritterStack.Coordination.Gates;

namespace CritterStack.Coordination.Plans;

/// <summary>
/// The spec project behind a spec run's half of an Event Model (critterstack#28): what <c>model plan</c> writes a gate's
/// test step from. Found on this machine by <see cref="SpecProjects.Find"/>; <see cref="PlanFromModel.Derive"/> only reads it.
/// </summary>
/// <param name="Assembly">The spec assembly, whose name the half was pushed under (<see cref="EventModelStore.SpecSourceFor"/>).</param>
/// <param name="Project">The project as <c>dotnet test --project</c> takes it from the checkout's root: its folder, or its
/// project file when the folder holds more than one or is the root itself. Always <c>/</c>-separated.</param>
/// <param name="Repository">The <c>owner/name</c> the half was pushed from, or null when that is not known.</param>
/// <param name="Namespaces">Every namespace the project's sources declare.</param>
/// <param name="Framework"><see cref="Xunit"/>, <c>nunit</c>, <c>mstest</c> or <c>tunit</c>, from its package references;
/// null when they do not say.</param>
public record SpecProject(string Assembly, string Project, string? Repository, IReadOnlyList<string> Namespaces, string? Framework)
{
    /// <summary>xUnit v3 on Microsoft.Testing.Platform, whose <c>--filter-namespace</c> picks out one chapter's specs.</summary>
    public const string Xunit = "xunit";
}

/// <summary>A gate <c>model plan</c> could not write a step for, and why: a person declares its test command.</summary>
public record GateWithoutStep(string Id, string Why);

/// <summary>
/// Finds the spec projects behind the spec runs' halves of a model (critterstack#28). A spec run pushes its half under its
/// assembly's name (<see cref="EventModelStore.SpecSourceFor"/>) with the checkout it ran in as the push's <c>root</c>; a
/// project file under that root whose assembly gives the same source name is the project. Only a root on this machine can be
/// read, and anything that cannot be read is no project, never a guess: the gate then keeps no step and the run says so.
/// </summary>
public static class SpecProjects
{
    /// <summary>How deep under a checkout's root a project file is looked for.</summary>
    public const int MaxDepth = 6;

    private static readonly string[] skipped = ["bin", "obj", "node_modules", "artifacts", "packages"];

    private static readonly Regex namespaceDeclaration =
        new(@"^\s*namespace\s+(?<name>[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*)", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>
    /// The spec project of every half of <paramref name="model"/> pushed from a checkout on this machine, newest push first,
    /// each project once. The application's own half (<see cref="EventModelStore.DefaultSource"/>) is never one.
    /// </summary>
    public static IReadOnlyList<SpecProject> Find(IReadOnlyList<EventModelSummary> models, string model, Func<string, string?> repositoryOfRoot)
    {
        var found = new List<SpecProject>();
        var sources = models.Where(x => string.Equals(x.Name, model, StringComparison.Ordinal)).SelectMany(x => x.Sources);
        foreach (var source in sources)
        {
            if (source.Source == EventModelStore.DefaultSource || source.Root is not { Length: > 0 } root || !Directory.Exists(root)) continue;
            if (FindIn(root, source.Source) is not { } project) continue;

            var repository = source.Repository ?? repositoryOfRoot(root.TrimEnd('/', '\\'));
            if (found.Any(x => x.Assembly == project.Assembly && x.Project == project.Project
                               && string.Equals(x.Repository, repository, StringComparison.OrdinalIgnoreCase)))
                continue;

            found.Add(project with { Repository = repository });
        }

        return found;
    }

    /// <summary>
    /// The one project under <paramref name="root"/> whose assembly a spec run would push as <paramref name="source"/>, or
    /// null for none or more than one.
    /// </summary>
    public static SpecProject? FindIn(string root, string source)
    {
        root = Path.GetFullPath(root);
        var matches = projectFiles(root, 0)
            .Select(file => (File: file, Assembly: assemblyOf(file, root)))
            .Where(x => string.Equals(EventModelStore.SpecSourceFor(x.Assembly), source, StringComparison.Ordinal))
            .ToList();
        if (matches.Count != 1) return null;

        var (file, assembly) = matches[0];
        var folder = Path.GetDirectoryName(file)!;
        var single = folder != root && Directory.GetFiles(folder, "*.*proj").Length == 1;
        var project = Path.GetRelativePath(root, single ? folder : file).Replace('\\', '/');

        return new SpecProject(assembly, project, null, namespacesIn(folder), frameworkOf(StepChecks.PropertySources(file, root)));
    }

    private static IEnumerable<string> projectFiles(string folder, int depth)
    {
        string[] files, folders;
        try
        {
            files = Directory.GetFiles(folder, "*.csproj");
            folders = Directory.GetDirectories(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files) yield return file;
        if (depth >= MaxDepth) yield break;

        foreach (var child in folders)
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var file in projectFiles(child, depth + 1)) yield return file;
        }
    }

    /// <summary>The project's <c>AssemblyName</c> when it states one plainly, else its file name.</summary>
    private static string assemblyOf(string file, string root)
    {
        var stated = StepChecks.PropertySources(file, root).FirstOrDefault()?
            .Descendants().Where(x => x.Name.LocalName == "AssemblyName").Select(x => x.Value.Trim()).LastOrDefault(x => x.Length > 0);
        return stated is not null && !stated.Contains("$(", StringComparison.Ordinal) ? stated : Path.GetFileNameWithoutExtension(file);
    }

    private static IReadOnlyList<string> namespacesIn(string folder)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in sourceFiles(folder, 0))
        {
            try
            {
                foreach (Match match in namespaceDeclaration.Matches(File.ReadAllText(file))) names.Add(match.Groups["name"].Value);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return names.ToList();
    }

    private static IEnumerable<string> sourceFiles(string folder, int depth)
    {
        string[] files, folders;
        try
        {
            files = Directory.GetFiles(folder, "*.cs");
            folders = Directory.GetDirectories(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files) yield return file;
        if (depth >= MaxDepth) yield break;

        foreach (var child in folders)
        {
            var name = Path.GetFileName(child);
            if (name.StartsWith('.') || skipped.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var file in sourceFiles(child, depth + 1)) yield return file;
        }
    }

    private static readonly (string Framework, string[] Packages)[] frameworks =
    [
        (SpecProject.Xunit, ["xunit", "Bobcat.Xunit"]),
        ("nunit", ["NUnit", "Bobcat.NUnit"]),
        ("mstest", ["MSTest", "Bobcat.MSTest"]),
        ("tunit", ["TUnit", "Bobcat.TUnit"])
    ];

    /// <summary>The test framework the project file and the <c>Directory.Build.props</c> above it reference, or null.</summary>
    private static string? frameworkOf(IReadOnlyList<XDocument> sources)
    {
        var references = sources.SelectMany(x => x.Descendants())
            .Where(x => x.Name.LocalName == "PackageReference")
            .Select(x => (string?)x.Attribute("Include") ?? "")
            .ToList();

        foreach (var (framework, packages) in frameworks)
        {
            if (references.Any(include => packages.Any(package => include.StartsWith(package, StringComparison.OrdinalIgnoreCase))))
                return framework;
        }

        return null;
    }
}
