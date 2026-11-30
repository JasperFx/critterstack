using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Stoat.Coordination.Runners;

/// <summary>
/// The pure half of <c>stoat runner</c>'s view of a checkout (stoat#85): which project it runs, the
/// runner id it gives it, whether the checkout is an agent's, and which file changes count.
/// </summary>
/// <summary>How a suite goes resident (Bobcat 0.30.0).</summary>
public enum ResidentHost
{
    /// <summary>The spec host itself, asked with <c>--resident</c>: a Gherkin suite, on either of
    /// Bobcat's entry points (<c>BobcatRunner.Run</c> since bobcat#398). Cold and warm.</summary>
    InProcess,

    /// <summary><c>bobcat resident &lt;host&gt;</c> beside it (bobcat#399): a projected suite, whose
    /// entry point belongs to its test framework and will never learn <c>--resident</c>. Cold and warm
    /// since Bobcat 0.31.0, when a projected run's bracket became per request (bobcat#402): warm runs
    /// in a test host held open in the testing platform's server mode, so it keeps the CLR warm but
    /// not the suite's own fixtures.</summary>
    OutOfProcess
}

public static partial class RunnerCheckout
{
    /// <summary>
    /// A runner id that is the same on every start of this project in this checkout, so Stoat keeps
    /// its queue and its commands' history across restarts: the checkout's folder and the project's
    /// name, for a person to read, and a hash of the project's full path, because two worktrees of
    /// one repository share a folder name often enough.
    /// </summary>
    /// <remarks>
    /// ⚠️ The PROJECT, not just the checkout. One repository routinely holds two suites — Stoat has
    /// Stoat.Specs and Stoat.ProjectedSpecs — and an id per checkout gave both the same one, so the
    /// second to start took over the first's registration and queue (found live on Bobcat 0.30.0,
    /// the first version to honour the id).
    /// </remarks>
    public static string RunnerIdFor(string checkoutPath, string projectPath)
    {
        var checkout = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkoutPath));
        var project = Path.GetFullPath(projectPath);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(project)))[..8];
        return $"{slug(Path.GetFileName(checkout), "runner")}-{slug(Path.GetFileNameWithoutExtension(project), "specs")}-{hash}";
    }

    private static string slug(string text, string fallback)
    {
        var slugged = new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        return slugged.Length == 0 ? fallback : slugged;
    }

    /// <summary>
    /// The project to run: a <c>.csproj</c> named outright, or the one project directly in a folder.
    /// Two in one folder is a refusal that names them, never a guess.
    /// </summary>
    public static (string? Project, string? Error) ResolveProject(string path, Func<string, IReadOnlyList<string>> projectsIn)
    {
        if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) return (path, null);

        var projects = projectsIn(path);
        return projects.Count switch
        {
            1 => (projects[0], null),
            0 => (null, $"no .csproj directly in {path} — name the spec project, or its folder"),
            _ => (null, $"more than one project in {path}: {string.Join(", ", projects.Select(Path.GetFileName))} — name one")
        };
    }

    /// <summary>
    /// An agent's checkout rather than a person's: a Claude Code worktree, or one <c>stoat run-plan</c>
    /// made (its branches are <c>stoat/{plan}/{node}</c>). A watching runner there contends with the
    /// agent's own builds for the same <c>obj/</c>, <c>bin/</c> and CPU, so it is refused unless asked for.
    /// </summary>
    public static bool IsAgentCheckout(string path, string? branch)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/.claude/worktrees/", StringComparison.Ordinal)
               || (branch?.StartsWith("stoat/", StringComparison.Ordinal) ?? false);
    }

    private static readonly HashSet<string> ignoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", "node_modules", "TestResults", ".vs", ".idea", ".vscode", ".claude"
    };

    /// <summary>
    /// Whether a change at this path (relative to the watched root) should rebuild. Build output,
    /// version control and editor state never do — a build writing its own output would otherwise
    /// trigger the next build, forever — and neither does an editor's swap or backup file.
    /// </summary>
    public static bool Counts(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return false;
        if (segments.Any(ignoredFolders.Contains)) return false;

        var file = segments[^1];
        return !(file.StartsWith('.') || file.EndsWith('~') || file.EndsWith(".swp", StringComparison.OrdinalIgnoreCase)
                 || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || file == "4913");
    }

    /// <summary>
    /// Whether a runner Stoat lists is the one this launch started: by the id it was handed, or —
    /// because Bobcat 0.29.0 mints its own id and ignores <c>BOBCAT_RUNNER_ID</c> — by the checkout it
    /// registered from, registered no earlier than the launch.
    /// </summary>
    public static bool IsThisLaunch(string runnerId, string repository, DateTimeOffset registeredAt,
        string ourId, string checkout, DateTimeOffset launchedAt)
        => registeredAt >= launchedAt - TimeSpan.FromSeconds(1)
           && (runnerId == ourId || samePath(repository, checkout));

    // macOS reports a temp folder as /private/var/… or /var/… depending on who asks.
    private static bool samePath(string a, string b)
    {
        static string normalized(string path)
        {
            var p = path.Replace('\\', '/').TrimEnd('/');
            return p.StartsWith("/private/", StringComparison.Ordinal) ? p["/private".Length..] : p;
        }

        return string.Equals(normalized(a), normalized(b), StringComparison.Ordinal);
    }

    // The packages that mean a test framework owns the entry point.
    private static readonly string[] testFrameworks =
        ["xunit", "xunit.v3", "TUnit", "NUnit", "MSTest", "Bobcat.Xunit", "Bobcat.TUnit", "Bobcat.NUnit", "Bobcat.MSTest"];

    [GeneratedRegex("<PackageReference\\s+Include=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex packageReference();

    /// <summary>
    /// How the project goes resident, read off its package references: a test framework's package
    /// means the framework owns the entry point, so the runner has to live beside it.
    /// </summary>
    public static ResidentHost HostFor(string projectXml)
    {
        var packages = packageReference().Matches(projectXml).Select(m => m.Groups[1].Value);
        return packages.Any(p => testFrameworks.Any(f => p.Equals(f, StringComparison.OrdinalIgnoreCase)
                                                       || p.StartsWith(f + ".", StringComparison.OrdinalIgnoreCase)))
            ? ResidentHost.OutOfProcess
            : ResidentHost.InProcess;
    }

    /// <summary>The build's first few errors, for "build failed: …" — the whole log is the console's.</summary>
    public static string BuildFailureDetail(IReadOnlyList<string> output)
    {
        var errors = output
            .Where(line => line.Contains(": error ", StringComparison.Ordinal))
            .Select(line => line.Trim())
            .Distinct()
            .Take(3)
            .ToList();

        if (errors.Count > 0) return string.Join("\n", errors);

        var tail = output.Where(line => line.Trim().Length > 0).TakeLast(3).Select(line => line.Trim());
        return string.Join("\n", tail);
    }
}
