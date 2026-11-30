using System.Text.Json;
using System.Text.RegularExpressions;
using Stoat.Coordination.NuGet;

namespace Stoat.Coordination.Runner;

/// <summary>Pack a publish node to its folder feed (stoat#217). With a <see cref="Recipe"/> the runner runs it; without, an agent works out how and records it.</summary>
/// <param name="Branch">The tree to pack: the repository's branch in the plan, else the plan's integration branch; null for the checkout's HEAD.</param>
public record PackStep(string NodeId, string Package, string Version, string Folder, string? Recipe, string? Cwd, TimeSpan? Timeout, string? Branch);

/// <summary>One pin to move: a consume node's package in its manifest (null for Central Package Management's own files).</summary>
public record PinEdit(string NodeId, string Package, string? Manifest, string Version);

/// <summary>Pins to move on one branch, committed together (stoat#218), or replayed to the real versions and pushed (stoat#220).</summary>
public record PinStep(string Branch, IReadOnlyList<PinEdit> Edits);

/// <param name="Pack">Packs to run, at most one per poll.</param>
/// <param name="PackByAgent">Publish nodes whose repository has no recorded way of packing: an agent works it out.</param>
/// <param name="Promote">Pins to move to a local pack, per branch.</param>
/// <param name="Replay">Branches whose rehearsed pins all have a real release: move them and push. Empty edits means every pin is real
/// already, and only the push may be left.</param>
/// <param name="Waiting">Announcements: what is held back, and why. Said once each, like <see cref="RunnerDecision.Skipped"/>.</param>
/// <param name="BumpPr">Real releases due on pins read from the default branch (stoat#226): one pin-bump PR for this repository carries them all.
/// Empty when none is due.</param>
public record PackageTrainDecision(
    IReadOnlyList<PackStep> Pack,
    IReadOnlyList<PackStep> PackByAgent,
    IReadOnlyList<PinStep> Promote,
    IReadOnlyList<PinStep> Replay,
    IReadOnlyList<SkippedNode> Waiting,
    IReadOnlyList<PinEdit> BumpPr);

/// <summary>
/// The package train's decisions, pure (stoat#217, #218, #220). The runner packs a publish node on a folder feed, moves the pins that take
/// it, and once the real releases ship moves those pins again and pushes. Every rule is about THIS checkout's repository only: a pack, a
/// pin commit or a push in another repository is that repository's runner's.
/// </summary>
/// <remarks>
/// Done stays observed throughout: a pack is done when the package is on the feed, a pin when the committed manifest reaches the version.
/// Nothing here reads an exit code as an answer.
/// </remarks>
public static class PackageTrain
{
    public const string NoBranch = "its pin is read from the default branch, and a local pack is never committed there: give the repository a branch in the plan's repos:";

    /// <summary>A real release due on the default branch (stoat#226): safe there, but the runner never commits to it, so a PR moves it.</summary>
    public static string OnDefaultBranch(string version)
        => $"its pin is on the default branch, where the runner never commits: a PR has to bump it to {version} (the plan lists it under Bump a package)";

    /// <summary>A pin another node of the plan moves (stoat#226): the runner leaves it alone, local pack or real release.</summary>
    public static string MovedBy(string node) => $"its pin is moved by '{node}' (bumped_by), so the runner leaves it alone";

    public static PackageTrainDecision Decide(IReadOnlyList<RunnerNode> nodes, RunnerConfig config, IReadOnlySet<string> busy,
        IReadOnlyDictionary<string, int> attempts, IReadOnlyDictionary<string, string> repoBranches, string? integration)
    {
        var pack = new List<PackStep>();
        var byAgent = new List<PackStep>();
        var waiting = new List<SkippedNode>();
        bool ours(string? repository) => repository is not null && string.Equals(repository, config.ProjectRepository, StringComparison.OrdinalIgnoreCase);
        string? branchOf(string? repository) => repository is not null && repoBranches.TryGetValue(repository, out var b) ? b : integration;

        foreach (var node in nodes.Where(x => x.Kind == "publish" && x.Pack is not null && config.InScope(x.Id)))
        {
            var view = node.Pack!;
            if (!ours(view.Repository) || node.Status == "done" || !node.Ready || busy.Contains(node.Id)) continue;
            if (node.ClaimedBy is not null && node.ClaimedBy != config.Agent) continue;
            if (attempts.GetValueOrDefault(node.Id) >= config.MaxAttempts) continue;

            if (view.Next is null)
            {
                waiting.Add(new SkippedNode(node.Id, $"no version to pack: {view.Why}"));
                continue;
            }

            var step = new PackStep(node.Id, node.Package ?? "", view.Next, view.Folder, view.Recipe, view.RecipeCwd, view.RecipeTimeout, branchOf(view.Repository));
            if (view.Recipe is null) byAgent.Add(step);
            else if (pack.Count == 0) pack.Add(step);
        }

        var consumes = nodes.Where(x => x.Kind == "consume" && x.Pin is not null && ours(x.Repo) && config.InScope(x.Id)).ToList();

        // A local pack's pins move as soon as it lands (stoat#218); a pin a rehearsal feeds that is due for its real release is the replay's.
        // A real release due on the default branch goes into one pin-bump PR (stoat#226), since the runner never commits there; a local pack
        // never reaches the default branch at all. A pin another node moves is left alone either way.
        var bumpPr = new List<PinEdit>();
        var promote = consumes
            .Where(x => x.BumpDue is not null && x.Ready && x.Pin!.Replay is null or "local")
            .Where(x =>
            {
                if (x.Pin!.BumpedBy is { } by)
                {
                    waiting.Add(new SkippedNode(x.Id, MovedBy(by)));
                    return false;
                }

                if (x.Pin!.Branch is not null) return true;
                if (LocalPacks.IsLocal(x.BumpDue)) waiting.Add(new SkippedNode(x.Id, NoBranch));
                else if (x.Pin.Rehearsal is null) bumpPr.Add(new PinEdit(x.Id, x.Pin.Package, x.Pin.Manifest, x.BumpDue!));
                else waiting.Add(new SkippedNode(x.Id, OnDefaultBranch(x.BumpDue!)));
                return false;
            })
            .GroupBy(x => x.Pin!.Branch!, StringComparer.Ordinal)
            .Select(g => new PinStep(g.Key, g.Select(x => new PinEdit(x.Id, x.Pin!.Package, x.Pin.Manifest, x.BumpDue!)).ToList()))
            .ToList();

        // The replay is per repository (decided 2026-11-05): nothing is pushed while one of its rehearsed pins still waits on a release,
        // because a push with a -local pin left is a branch whose CI cannot restore.
        var replay = new List<PinStep>();
        var rehearsed = consumes.Where(x => x.Pin!.Rehearsal is not null).ToList();
        if (rehearsed.Count > 0)
        {
            var unreleased = rehearsed.Where(x => x.Pin!.Replay is "local" or null).ToList();
            if (unreleased.Count > 0)
            {
                if (rehearsed.Any(x => x.Pin!.Replay == "due"))
                    waiting.Add(new SkippedNode(config.ProjectRepository ?? "this repository",
                        $"replay waits for {string.Join(", ", unreleased.Select(x => $"{x.Pin!.Package} ({x.Id})"))} to be published to the real feed"));
            }
            else
            {
                replay.AddRange(rehearsed.Where(x => x.Pin!.Branch is not null)
                    .GroupBy(x => x.Pin!.Branch!, StringComparer.Ordinal)
                    .Select(g => new PinStep(g.Key, g.Where(x => x.Pin!.Replay == "due" && x.Pin.Real is not null)
                        .Select(x => new PinEdit(x.Id, x.Pin!.Package, x.Pin.Manifest, x.Pin.Real!)).ToList())));
            }
        }

        return new PackageTrainDecision(pack, byAgent, promote, replay, waiting, bumpPr);
    }
}

/// <summary>A pull request GitHub reports for the pin-bump branch: its number, <c>OPEN</c> / <c>CLOSED</c> / <c>MERGED</c>, title and link.</summary>
public record BranchPr(int Number, string State, string Title, string Url);

public enum PinBumpKind
{
    /// <summary>No PR is open for the branch: cut it fresh from the default branch, commit the pins, push, open one.</summary>
    Open,

    /// <summary>The branch's PR is open: commit any pin it lacks onto the branch and push. Never a second PR.</summary>
    Update,

    /// <summary>Do nothing, and say why once.</summary>
    Leave
}

public record PinBumpAction(PinBumpKind Kind, string Why, BranchPr? Pr = null);

/// <summary>
/// The pin-bump PR (stoat#226), pure: a real release due on a pin read from the default branch, where the runner never commits, goes into ONE
/// PR per repository on a branch named for the plan, so every poll finds the same branch and never opens a second PR. The PR is recorded on each
/// consume node it carries, and lands under that node's merge policy (a person, unless a person said merge-on-green); the pin's own observation is
/// what makes the node done.
/// </summary>
public static class PinBumpPrs
{
    public static string BranchFor(string plan) => $"stoat/bump-pins-{plan}";

    /// <summary>The number at the end of the URL <c>gh pr create</c> prints, or null.</summary>
    public static int? NumberOf(string url)
        => url.Trim().TrimEnd('/') is var trimmed && int.TryParse(trimmed[(trimmed.LastIndexOf('/') + 1)..], out var number) ? number : null;

    /// <summary>The PR's title, by package so the same pins always title the same PR: what a closed one is recognised by.</summary>
    public static string TitleFor(IReadOnlyList<PinEdit> edits)
        => "Bump " + string.Join(", ", edits.OrderBy(x => x.Package, StringComparer.OrdinalIgnoreCase)
            .Select(x => $"{x.Package} to {x.Version}").Distinct(StringComparer.Ordinal));

    public static string BodyFor(string plan, IReadOnlyList<PinEdit> edits)
        => $"""
            Opened by `stoat run-plan {plan}` (stoat#226): these releases have shipped, and the pins are read from the default branch, where the runner never commits.

            {string.Join("\n", edits.Select(x => $"- `{x.Package}` to {x.Version} (node `{x.NodeId}`)"))}

            If another PR already bumps these pins, close this one and give the consume nodes `bumped_by:` naming the node that does.
            """;

    /// <summary>
    /// What to do with the branch's PRs as GitHub reports them. An open one is updated, never duplicated. A merged or closed one with this very
    /// title is left alone: merged, its pins are about to be observed; closed, a person said no, and opening it again every poll would argue.
    /// </summary>
    public static PinBumpAction Decide(IReadOnlyList<PinEdit> edits, IReadOnlyList<BranchPr> prs)
    {
        if (edits.Count == 0) return new PinBumpAction(PinBumpKind.Leave, "no pin is due");

        if (prs.FirstOrDefault(x => x.State == "OPEN") is { } open)
            return new PinBumpAction(PinBumpKind.Update, $"#{open.Number} is open for the pin bump ({open.Url})", open);

        var title = TitleFor(edits);
        var same = prs.Where(x => x.Title == title).OrderByDescending(x => x.Number).FirstOrDefault();
        return same switch
        {
            { State: "MERGED" } => new PinBumpAction(PinBumpKind.Leave, $"#{same.Number} bumped these pins and is merged: the pins are observed on the next sweep", same),
            { } => new PinBumpAction(PinBumpKind.Leave,
                $"#{same.Number} bumped these pins and a person closed it: bump them by hand, or give the consume nodes bumped_by naming the node that does", same),
            null => new PinBumpAction(PinBumpKind.Open, $"no open PR for {string.Join(", ", edits.Select(x => x.NodeId))}")
        };
    }
}

/// <summary>
/// Moving a pin in a manifest's text, pure (stoat#218). Only the version changes, in place, so the commit's diff is the one line a person would
/// have written: an XML or JSON round trip would reformat the file.
/// </summary>
public static class PinEdits
{
    /// <summary>
    /// The files with <paramref name="package"/> moved to <paramref name="version"/>: the first file that pins it (precedence order, as
    /// <see cref="GitHub.PackagePins.FindPin"/> reads them), or the property it pins through (<c>Version="$(MartenVersion)"</c>, edited where the
    /// property is defined). Null when no file pins the package: there is nothing to move, and adding a reference is not a pin bump.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? Apply(IReadOnlyList<(string Path, string Text)> files, string package, string version)
    {
        foreach (var (path, text) in files)
        {
            if (GitHub.PackagePins.IsNpmManifest(path))
            {
                if (npm(text, package, version) is { } edited) return new Dictionary<string, string> { [path] = edited };
                continue;
            }

            foreach (Match element in packageElement.Matches(text))
            {
                if (!string.Equals(element.Groups["include"].Value, package, StringComparison.OrdinalIgnoreCase)) continue;
                var attribute = versionAttribute.Match(element.Value);
                if (!attribute.Success) continue;

                var current = attribute.Groups["v"].Value;
                if (propertyReference.Match(current.Trim()) is { Success: true } reference)
                    return property(files, path, reference.Groups[1].Value, version);

                var tag = element.Value[..attribute.Groups["v"].Index] + version + element.Value[(attribute.Groups["v"].Index + attribute.Groups["v"].Length)..];
                return new Dictionary<string, string> { [path] = text[..element.Index] + tag + text[(element.Index + element.Length)..] };
            }
        }

        return null;
    }

    /// <summary>Every version a file pins that a local pack wrote (stoat#220): what must be gone before a branch is pushed.</summary>
    public static IReadOnlyList<string> LocalVersionsIn(string text)
        => anyVersion.Matches(text).Select(x => x.Groups["v"].Value).Where(LocalPacks.IsLocal).Distinct(StringComparer.Ordinal).ToList();

    private static IReadOnlyDictionary<string, string>? property(IReadOnlyList<(string Path, string Text)> files, string pinning, string name, string version)
    {
        var element = new Regex($@"<{Regex.Escape(name)}>(?<v>[^<]*)</{Regex.Escape(name)}>");
        foreach (var (path, text) in files.OrderBy(x => x.Path == pinning ? 0 : 1))
        {
            if (element.Match(text) is not { Success: true } found) continue;
            var value = found.Groups["v"];
            return new Dictionary<string, string> { [path] = text[..value.Index] + version + text[(value.Index + value.Length)..] };
        }

        return null;
    }

    private static string? npm(string json, string package, string version)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        var spec = new Regex($"(\"{Regex.Escape(package)}\"\\s*:\\s*\")(?<prefix>[\\^~>=v]*)(?<v>[^\"]+)(\")");
        var match = spec.Match(json);
        if (!match.Success) return null;

        var value = match.Groups["v"];
        return json[..value.Index] + version + json[(value.Index + value.Length)..];
    }

    private static readonly Regex packageElement =
        new(@"<(?:PackageVersion|PackageReference)\b[^>]*\bInclude\s*=\s*""(?<include>[^""]+)""[^>]*>", RegexOptions.Compiled);

    private static readonly Regex versionAttribute = new(@"\bVersion\s*=\s*""(?<v>[^""]*)""", RegexOptions.Compiled);

    private static readonly Regex propertyReference = new(@"^\$\(([A-Za-z_][A-Za-z0-9_.\-]*)\)$", RegexOptions.Compiled);

    private static readonly Regex anyVersion = new(@"(?:\bVersion\s*=\s*""(?<v>[^""]+)"")|(?:<\w*Version>(?<v>[^<]+)</\w*Version>)|(?::\s*""[\^~>=v]*(?<v>\d[^""]*)"")", RegexOptions.Compiled);
}
