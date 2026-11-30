namespace Stoat.Coordination.GitHub;

/// <summary>
/// A node whose own merge turned its repository's default branch red (stoat#259): the branch, the commit its PR's merge made,
/// the PR, what fails there, and since when.
/// </summary>
/// <param name="Repo">The repository, <c>owner/name</c>.</param>
/// <param name="Commit">The merge commit (a squash merge's one commit, or the merge commit) the branch went red on.</param>
/// <param name="Pr">The merged PR's number; <paramref name="Url"/> is its page.</param>
/// <param name="Since">When the sweep first saw the branch red.</param>
/// <param name="FixNode">The plan node, <c>plan/node</c>, whose brief carries <see cref="BaseBreaks.Marker"/> for this red: the fix exists,
/// so a person owes nothing more here. Null while none does.</param>
public record BrokeBaseView(string Repo, string Branch, string Commit, int Pr, string Url, IReadOnlyList<string> Checks, IReadOnlyList<string> Tests,
    DateTimeOffset Since, string? FixNode = null)
{
    /// <summary>"merged #819 · main red since 7c438f1 (NETSDK1045, build)", the card's amber line.</summary>
    public string Describe()
    {
        var failing = Tests.Concat(Checks).Distinct(StringComparer.Ordinal).Take(3).ToList();
        return $"merged #{Pr} · {Branch} red since {Commit[..Math.Min(7, Commit.Length)]}" + (failing.Count > 0 ? $" ({string.Join(", ", failing)})" : "");
    }
}

/// <summary>
/// Which node turned a default branch red (stoat#259, design #248 case 3.1). Pure: the node whose merged PR's merge commit is exactly the
/// commit the sweep saw the branch turn red on. A squash merge's commit is its merge commit, so both shapes match. Anything looser would
/// blame a node for a red it did not cause: a red that began at a commit no node merged is attributed to nothing, and so is a red the sweep
/// never saw turn (<see cref="BaseRedView.Turned"/>), whose <see cref="BaseRedView.Since"/> is only the latest commit when this process
/// first looked.
/// </summary>
public static class BaseBreaks
{
    private const string MarkerPrefix = "stoat-base-red:";

    /// <summary>
    /// What a fix node's brief carries for one red (<c>stoat-base-red:{repo}@{sha}</c>), the way <c>RealizedIssues.Marker</c> stops a
    /// duplicate issue: a node whose brief has it is the fix, so <c>fix-base</c> stops being a person's need, and a runner proposing a fix
    /// (stoat#260) never adds a second. It must never change.
    /// </summary>
    public static string Marker(string repo, string sha) => $"{MarkerPrefix}{repo}@{sha}";

    /// <summary>The nodes among <paramref name="nodes"/> whose merge turned <paramref name="red"/>'s branch red; empty when none did.</summary>
    public static IReadOnlyList<NodeStatusView> For(BaseRedView red, IEnumerable<NodeStatusView> nodes)
        => nodes.Where(node => (node.Prs ?? []).Any(pr => turnedRed(pr, red))).ToList();

    /// <summary>
    /// This node's merge turned its repository's default branch red, or null. Each of its PRs carries the default branch's red as
    /// <see cref="PullRequestView.BaseRed"/> when it targets it, so the match never crosses repositories.
    /// </summary>
    /// <param name="briefs">Every plan node's brief by <c>plan/node</c>: where a fix node is found by its <see cref="Marker"/>.</param>
    public static BrokeBaseView? Of(NodeStatusView node, string repo, IEnumerable<(string Node, string Brief)> briefs)
    {
        foreach (var pr in node.Prs ?? [])
        {
            if (pr.BaseRed is not { } red || !turnedRed(pr, red)) continue;

            var marker = Marker(repo, pr.MergeCommit!);
            var fix = briefs.FirstOrDefault(x => x.Brief.Contains(marker, StringComparison.OrdinalIgnoreCase)).Node;
            return new BrokeBaseView(repo, red.Branch, pr.MergeCommit!, pr.Number, pr.Url, red.Checks, red.Tests, red.SinceAt, fix);
        }

        return null;
    }

    /// <summary>Whether any brief carries a base-red marker at all: what lets a status read skip the search on every node.</summary>
    public static bool Mentions(string? brief) => brief?.Contains(MarkerPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The PR merged into <paramref name="red"/>'s branch, and its merge commit is exactly where the sweep saw that branch turn red.</summary>
    private static bool turnedRed(PullRequestView pr, BaseRedView red)
        => pr is { State: "merged", MergeCommit: { } commit, BaseRed: { } own }
           && own.Branch == red.Branch
           && red is { Turned: true, Since: { } since }
           && string.Equals(commit, since, StringComparison.OrdinalIgnoreCase);
}
