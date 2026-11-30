using System.Text.Json;
using System.Xml.Linq;

namespace Stoat.Coordination.GitHub;

/// <summary>
/// The pinned version of one package in one repository's committed package config — the
/// observation a consume node's status derives from. Null Version means the repo does not
/// reference the package (yet): for a consume node that's "the upgrade hasn't happened",
/// which is a normal state, not an error.
/// </summary>
/// <param name="Branch">The branch the config was read from (stoat#156), or null for the remote's default
/// branch. Part of the pin's identity: the same package on main and on a release train's integration
/// branch are two observations, so one going stale never hides behind the other.</param>
/// <param name="Worktree">When the file was read from a run-plan's integration worktree on this machine rather
/// than from GitHub, its path: the branch lives there before anything is pushed. Null for a GitHub read.</param>
/// <param name="FellBackTo">When <see cref="Branch"/> is a plan's integration branch the repository does not have yet
/// (run-plan cuts it lazily), the default branch Version and Source were read from instead (decided 2026-10-22). Null
/// when the branch was read. Only a node whose branch is IMPLIED takes the fallback; one that named the branch reads
/// it as not there.</param>
public record PackagePin(
    string Repo,
    string Package,
    string? Version,
    string? Source,
    DateTimeOffset ObservedAt,
    string? Branch = null,
    string? Worktree = null,
    string? FellBackTo = null)
{
    public static string KeyFor(string repo, string package, string? branch = null)
        => branch is null ? $"{repo}|{package.ToLowerInvariant()}" : $"{repo}@{branch}|{package.ToLowerInvariant()}";

    /// <summary>Same pin from the same file, read from the same place — timestamp ignored. The branch being
    /// created, so the fallback ends, is news even when the version is the same.</summary>
    public bool SameAs(PackagePin other)
        => Version == other.Version && Source == other.Source && Worktree == other.Worktree && FellBackTo == other.FellBackTo;

    /// <summary>Where the pin was read, for a node's detail: nothing for the default branch on GitHub, <c> on net11</c>
    /// for a named branch there, <c> in /path/to/worktree on net11</c> for a run-plan's integration worktree, and
    /// <c> on main (integration branch net11 not created in JasperFx/x yet)</c> for the fallback.</summary>
    public string Where
        => Worktree is not null ? $" in {Worktree} on {Branch}"
            : FellBackTo is not null ? $" on {FellBackTo} (integration branch {Branch} not created in {Repo} yet)"
            : Branch is not null ? $" on {Branch}" : "";

    /// <summary>What a node that NAMED the branch reads (decided 2026-10-22): a branch somebody named and that does
    /// not exist has no files, exactly as before the fallback existed, so it never borrows the default branch's pin.</summary>
    public PackagePin AsNamed() => FellBackTo is null ? this : this with { Version = null, Source = null, FellBackTo = null };
}

/// <summary>Snapshot of the <c>PackagePinState</c> documents, same shape and same change detection
/// as the other observation caches.</summary>
public sealed class PackagePinCache
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, PackagePin> _pins = new();

    public bool Upsert(PackagePin pin)
    {
        var key = PackagePin.KeyFor(pin.Repo, pin.Package, pin.Branch);
        lock (_gate)
        {
            var changed = !_pins.TryGetValue(key, out var last)
                          || !last.SameAs(pin);
            _pins[key] = pin;
            return changed;
        }
    }

    public PackagePin? Find(string repo, string package, string? branch = null)
    {
        lock (_gate) return _pins.GetValueOrDefault(PackagePin.KeyFor(repo, package, branch));
    }
}

/// <summary>
/// The pure wire half of pin observation: fetch a repository's package-config files as blobs
/// in one GraphQL query, then read pinned versions out of the MSBuild XML. Central Package
/// Management's conventional locations only — the repo root and src/ — because that is the
/// JasperFx convention and scanning every csproj through an API is a different tool.
/// </summary>
public static class PackagePins
{
    /// <summary>Candidate config paths, in the order a defined pin wins.</summary>
    public static readonly string[] ConfigPaths = ["Directory.Packages.props", "src/Directory.Packages.props"];

    private static readonly string[] aliases = ["root", "src"];

    /// <summary>
    /// The query for a repository's pin files: the two conventional locations, plus any
    /// <paramref name="manifests"/> a consume node names (stoat#12) — one GraphQL round trip
    /// either way. Manifests are aliased by position (<c>m0</c>, <c>m1</c>, …) because a path is
    /// not a valid GraphQL name. The files come from <paramref name="branch"/>'s head (stoat#156), or
    /// <c>HEAD</c>, the remote's default branch, when none is named.
    /// </summary>
    public static string BuildQuery(string owner, string name, IReadOnlyList<string>? manifests = null, string? branch = null)
    {
        var revision = branch ?? "HEAD";
        var blobs = string.Join(" ", pathsAndAliases(manifests).Select(x =>
            $"{x.Alias}: object(expression: \"{revision}:{x.Path}\") {{ ... on Blob {{ text }} }}"));

        // A named branch also asks whether it exists, and what the default branch is called: a missing branch and a
        // missing file are both a null blob, and only the first lets an integration branch fall back (2026-10-22).
        var branchFacts = branch is null
            ? ""
            : $" {BranchRefAlias}: ref(qualifiedName: \"refs/heads/{branch}\") {{ name }} defaultBranchRef {{ name }}";

        return $"query {{ repository(owner: \"{owner}\", name: \"{name}\") {{ {blobs}{branchFacts} }} }}";
    }

    private const string BranchRefAlias = "branchRef";

    /// <summary>
    /// Whether the branch a query named exists on the remote, and the default branch's name, from the
    /// <see cref="BuildQuery"/> response. A response that does not carry the answer (no branch was named, or the
    /// field is absent) counts as existing: Stoat never says a branch is missing without GitHub saying so.
    /// </summary>
    public static (bool Exists, string? DefaultBranch) ParseBranch(string responseJson)
    {
        using var document = JsonDocument.Parse(responseJson);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("repository", out var repository) || repository.ValueKind != JsonValueKind.Object)
        {
            return (true, null);
        }

        var exists = !repository.TryGetProperty(BranchRefAlias, out var branchRef) || branchRef.ValueKind != JsonValueKind.Null;
        var defaultBranch = repository.TryGetProperty("defaultBranchRef", out var head) && head.ValueKind == JsonValueKind.Object
                            && head.TryGetProperty("name", out var named) ? named.GetString() : null;
        return (exists, defaultBranch);
    }

    /// <summary>
    /// The same files read from a checkout on disk (stoat#156): a run-plan's integration worktree, where a
    /// plan's branch lives before anything is pushed. Same paths, same order, same shape as
    /// <see cref="ParseResponse"/>, so what follows cannot tell the two apart. A file that is not there is
    /// simply absent, as a null blob is.
    /// </summary>
    public static IReadOnlyList<(string Path, string Xml)> ReadFiles(string checkout, IReadOnlyList<string>? manifests = null)
    {
        var files = new List<(string, string)>();
        foreach (var (_, path) in pathsAndAliases(manifests))
        {
            var file = Path.Combine(checkout, path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(file)) files.Add((path, File.ReadAllText(file)));
        }

        return files;
    }

    private static IEnumerable<(string Alias, string Path)> pathsAndAliases(IReadOnlyList<string>? manifests)
    {
        for (var i = 0; i < ConfigPaths.Length; i++) yield return (aliases[i], ConfigPaths[i]);

        var extra = (manifests ?? []).Where(m => !ConfigPaths.Contains(m)).Distinct().ToList();
        for (var i = 0; i < extra.Count; i++) yield return ($"m{i}", extra[i]);
    }

    /// <summary>
    /// The fetched files as (path, text) pairs: the conventional locations in pin-precedence
    /// order, then the named manifests. A file that is not there is simply absent.
    /// </summary>
    public static IReadOnlyList<(string Path, string Xml)> ParseResponse(
        string responseJson, IReadOnlyList<string>? manifests = null)
    {
        using var document = JsonDocument.Parse(responseJson);

        if (!document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("repository", out var repository)
            || repository.ValueKind != JsonValueKind.Object)
        {
            var reason = document.RootElement.TryGetProperty("errors", out var errors)
                ? errors.ToString()
                : "no data in response";
            throw new InvalidOperationException($"GitHub gave no repository data for a pin query: {reason}");
        }

        var files = new List<(string, string)>();
        foreach (var (alias, path) in pathsAndAliases(manifests))
        {
            if (repository.TryGetProperty(alias, out var blob)
                && blob.ValueKind == JsonValueKind.Object
                && blob.TryGetProperty("text", out var text)
                && text.GetString() is { } xml)
            {
                files.Add((path, xml));
            }
        }

        return files;
    }

    /// <summary>
    /// The pin one named manifest declares for a package (stoat#12). A <c>package.json</c> is read
    /// as npm dependencies; any other file as MSBuild XML, by the same rules as
    /// <see cref="FindPin"/>. Source is the manifest whenever the file was there — so a null
    /// Source means the FILE is missing, which is a wiring fault, and a null Version with a Source
    /// means the file does not depend on the package.
    /// </summary>
    public static (string? Version, string? Source) FindPinIn(
        IReadOnlyList<(string Path, string Xml)> files, string manifest, string package)
    {
        var file = files.FirstOrDefault(f => f.Path == manifest);
        if (file.Path is null) return (null, null);

        var version = IsNpmManifest(manifest)
            ? npmPin(file.Xml, package)
            : FindPin([file], package).Version;

        return (version, manifest);
    }

    /// <summary>A consume node's manifest is npm's when it is a <c>package.json</c>.</summary>
    public static bool IsNpmManifest(string manifest)
        => manifest == "package.json" || manifest.EndsWith("/package.json", StringComparison.Ordinal);

    private static readonly string[] npmDependencySections =
        ["dependencies", "devDependencies", "peerDependencies", "optionalDependencies"];

    private static string? npmPin(string json, string package)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var section in npmDependencySections)
            {
                if (document.RootElement.TryGetProperty(section, out var dependencies)
                    && dependencies.ValueKind == JsonValueKind.Object
                    && dependencies.TryGetProperty(package, out var spec)
                    && spec.GetString() is { } text)
                {
                    return NpmFloor(text);
                }
            }
        }
        catch (JsonException)
        {
            // A package.json that will not parse defines nothing, as an unparseable props file does.
        }

        return null;
    }

    /// <summary>
    /// The version an npm dependency spec GUARANTEES — the floor of its range — which is what a
    /// committed pin can honestly be compared against: <c>0.2.0</c>, <c>^0.2.0</c>, <c>~0.2.0</c>,
    /// <c>&gt;=0.2.0</c> and <c>npm:@x/y@^0.2.0</c> all promise at least 0.2.0. Anything without
    /// one floor (<c>*</c>, <c>latest</c>, <c>1.x</c>, a <c>||</c> or two-sided range, a git or file
    /// source, <c>workspace:</c>) is returned verbatim, so the node reports what is pinned and
    /// waits rather than guessing that an open range has caught up.
    /// </summary>
    public static string NpmFloor(string spec)
    {
        var text = spec.Trim();

        // An alias — "npm:@scope/name@^1.2.3" — pins the version after its LAST '@'.
        if (text.StartsWith("npm:", StringComparison.Ordinal))
        {
            var at = text.LastIndexOf('@');
            if (at > "npm:".Length) text = text[(at + 1)..];
        }

        if (text.Contains(' ') || text.Contains("||")) return spec;

        var floor = text.TrimStart('^', '~', '=', '>', 'v');
        return NuGet.PackageVersion.TryParse(floor) is not null ? floor : spec;
    }

    /// <summary>
    /// The version the files pin for one package — first file (in precedence order) that
    /// defines it wins. Reads <c>PackageVersion</c> (CPM) and <c>PackageReference</c>
    /// entries; a file that will not parse as XML simply defines nothing. A version written as an
    /// MSBuild property (<c>Version="$(BobcatVersion)"</c>, how Marten pins Bobcat's packages together)
    /// is resolved from a <c>&lt;BobcatVersion&gt;</c> element in any of the files, the pinning file first;
    /// one that resolves nowhere is returned as written, so it never reads as a version it is not.
    /// </summary>
    public static (string? Version, string? Source) FindPin(
        IReadOnlyList<(string Path, string Xml)> files, string package)
    {
        foreach (var (path, xml) in files)
        {
            string? version;
            try
            {
                version = XDocument.Parse(xml).Descendants()
                    .Where(x => x.Name.LocalName is "PackageVersion" or "PackageReference")
                    .Where(x => string.Equals((string?)x.Attribute("Include"), package, StringComparison.OrdinalIgnoreCase))
                    .Select(x => (string?)x.Attribute("Version"))
                    .FirstOrDefault(x => x is not null);
            }
            catch
            {
                continue;
            }

            if (version is not null) return (resolveProperty(version, path, files), path);
        }

        return (null, null);
    }

    private static readonly System.Text.RegularExpressions.Regex propertyReference =
        new(@"^\$\(([A-Za-z_][A-Za-z0-9_.\-]*)\)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary><c>$(Name)</c> → the value of a <c>&lt;Name&gt;</c> property: the pinning file first, then the others in order.</summary>
    private static string resolveProperty(string version, string path, IReadOnlyList<(string Path, string Xml)> files)
    {
        var match = propertyReference.Match(version.Trim());
        if (!match.Success) return version;

        var name = match.Groups[1].Value;
        foreach (var (_, xml) in files.OrderBy(f => f.Path == path ? 0 : 1))
        {
            try
            {
                var value = XDocument.Parse(xml).Descendants()
                    .Where(x => x.Name.LocalName == name && x.Parent?.Name.LocalName == "PropertyGroup")
                    .Select(x => x.Value.Trim())
                    .FirstOrDefault(v => v.Length > 0);
                if (value is not null) return value;
            }
            catch
            {
                // a file that will not parse defines nothing
            }
        }

        return version;
    }
}
