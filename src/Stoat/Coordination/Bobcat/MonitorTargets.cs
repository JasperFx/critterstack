using System.Text.RegularExpressions;
using Stoat.Console.Hosting;

namespace Stoat.Coordination.Bobcat;

/// <summary>
/// The <c>BOBCAT_MONITOR_URL</c> Stoat hands everything it launches that might run a Bobcat suite
/// (stoat#128): whatever the person already set, plus Stoat's own run receiver.
/// </summary>
/// <remarks>
/// <para>
/// Bobcat reads the variable as a list and publishes to every URL in it (bobcat#530), so Stoat adds
/// itself rather than taking the run away from anyone. An unset variable means "5525" to a
/// publisher, so it becomes <c>bobcat ui</c>'s address plus the receiver: setting the variable
/// replaces the default, and a run Stoat launched must still reach the UI a person is watching.
/// </para>
/// <para>
/// ⚠️ <b>A Bobcat from before the list reads the whole value as ONE URL</b>, and a list is not a URL:
/// 0.60.4's <c>MonitorPublisher.TryConnect</c> builds the <c>Uri</c> outside its try, so the
/// <c>UriFormatException</c> escapes into the test run. A checkout that pins Bobcat at 0.60.4 or
/// earlier therefore gets the receiver alone — its gates keep working, and its runs miss
/// <c>bobcat ui</c> until it moves to a Bobcat that fans out.
/// </para>
/// </remarks>
public static partial class MonitorTargets
{
    /// <summary>Bobcat's own variable.</summary>
    public const string Variable = "BOBCAT_MONITOR_URL";

    /// <summary>The newest Bobcat that reads <see cref="Variable"/> as a single URL.</summary>
    public static readonly Version LastSingleUrlBobcat = new(0, 60, 4);

    /// <summary>
    /// <paramref name="existing"/> read as a list (comma or semicolon separated, the way Bobcat reads
    /// it), with <paramref name="receiver"/> added once. <paramref name="receiverFirst"/> puts the
    /// receiver at the front, for a resident runner: it takes its commands from the FIRST URL only.
    /// </summary>
    public static string Compose(string? existing, string receiver, bool receiverFirst = false)
    {
        var urls = new List<string>();
        foreach (var part in (existing ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var url = part.Trim();
            if (url.Length > 0 && !urls.Any(x => same(x, url))) urls.Add(url);
        }

        if (urls.Count == 0) urls.Add(RunReceiver.BobcatUiUrl);

        urls.RemoveAll(x => same(x, receiver));
        if (receiverFirst) urls.Insert(0, receiver);
        else urls.Add(receiver);

        return string.Join(',', urls);
    }

    /// <summary>
    /// What to set on a process started in <paramref name="checkout"/>: <see cref="Compose"/>, or the
    /// receiver alone when the checkout pins a Bobcat that cannot read a list.
    /// </summary>
    public static string For(string? existing, string receiver, string? checkout, bool receiverFirst = false)
        => checkout is not null && PinnedBobcat(checkout) is { } pinned && pinned <= LastSingleUrlBobcat
            ? receiver
            : Compose(existing, receiver, receiverFirst);

    /// <summary>Set <see cref="Variable"/> on a process's environment, keeping what it inherited.</summary>
    public static void Apply(IDictionary<string, string?> environment, string receiver, string? checkout, bool receiverFirst = false)
    {
        environment.TryGetValue(Variable, out var existing);
        environment[Variable] = For(existing, receiver, checkout, receiverFirst);
    }

    /// <summary>
    /// The lowest Bobcat package version the checkout pins, from its <c>Directory.Packages.props</c> and
    /// project files; null when it pins none (a project reference to Bobcat's source, a version from
    /// an MSBuild property, or no Bobcat at all), or when <paramref name="checkout"/> is in no git
    /// checkout — the walk is bounded by the repository it reads, never a whole temp directory.
    /// </summary>
    public static Version? PinnedBobcat(string checkout)
    {
        if (repositoryRoot(checkout) is not { } root) return null;

        Version? lowest = null;
        var visited = 0;
        foreach (var file in buildFiles(root, () => ++visited <= MaxDirectories))
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (Match element in PackageElement().Matches(text))
            {
                if (PackageInclude().Match(element.Value) is not { Success: true } include) continue;
                if (!BobcatPackages.Contains(include.Groups[1].Value)) continue;
                if (PackageVersion().Match(element.Value) is not { Success: true } version) continue;
                if (parse(version.Groups[1].Value) is not { } parsed) continue;
                if (lowest is null || parsed < lowest) lowest = parsed;
            }
        }

        return lowest;
    }

    /// <summary>Bobcat's packages that carry (or depend on) its publisher.</summary>
    private static readonly HashSet<string> BobcatPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bobcat", "Bobcat.Xunit", "Bobcat.TUnit", "Bobcat.NUnit", "Bobcat.MSTest", "Bobcat.Supervisor",
    };

    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".idea", "artifacts",
    };

    /// <summary>A ceiling on the walk, so an unusual checkout costs a launch milliseconds, not minutes.</summary>
    private const int MaxDirectories = 2000;

    private static string? repositoryRoot(string directory)
    {
        for (var at = new DirectoryInfo(Path.GetFullPath(directory)); at is not null; at = at.Parent)
        {
            var git = Path.Combine(at.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return at.FullName;
        }

        return null;
    }

    private static IEnumerable<string> buildFiles(string root, Func<bool> more, int depth = 0)
    {
        if (depth > 4 || !more() || !Directory.Exists(root)) yield break;

        string[] files, directories;
        try
        {
            files = Directory.GetFiles(root);
            directories = Directory.GetDirectories(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (name.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }

        foreach (var directory in directories)
        {
            if (Skipped.Contains(Path.GetFileName(directory))) continue;
            foreach (var file in buildFiles(directory, more, depth + 1)) yield return file;
        }
    }

    private static Version? parse(string text)
    {
        var numeric = text.Split('-', '+')[0].Trim();
        return Version.TryParse(numeric, out var version) ? version : null;
    }

    private static bool same(string a, string b)
        => Uri.TryCreate(a.Trim(), UriKind.Absolute, out var x) && Uri.TryCreate(b.Trim(), UriKind.Absolute, out var y)
            ? Uri.Compare(x, y, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
            : string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Package(?:Version|Reference)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex PackageElement();

    [GeneratedRegex(@"\b(?:Include|Update)\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex PackageInclude();

    [GeneratedRegex(@"\bVersion\s*=\s*""([^""$]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex PackageVersion();
}
