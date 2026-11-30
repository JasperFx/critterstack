using System.Text.RegularExpressions;

namespace Stoat.Coordination.Runner;

/// <summary>A pull request named by its GitHub URL.</summary>
public record PullRequestLink(string Repo, int Number, string Url);

/// <summary>
/// Which PRs the runner links to an issue node after its worker exits (stoat#265), pure. GitHub attaches a PR to its issue only through a closing
/// keyword, so a worker's "Part of #n" PR never reached its node, and #5475 sat green for two hours where merge-on-green could not see it.
/// </summary>
public static partial class PrLinks
{
    /// <summary>
    /// What the session OPENED (its journal: the URL <c>gh pr create</c> printed) is the worker's PR, every one in the node's repository. Only
    /// when it opened none here (no hooks, a lean worker) is its final message read, and then only a message naming exactly ONE PR in the
    /// repository: a worker's closing words mention other PRs too ("conflicts with #5481"), and linking one of those would put someone
    /// else's PR under this node's merge policy.
    /// </summary>
    public static IReadOnlyList<PullRequestLink> ToLink(string repo, IEnumerable<string> opened, string? finalMessage)
    {
        var fromJournal = inRepo(repo, opened.SelectMany(Find)).ToList();
        if (fromJournal.Count > 0) return fromJournal;

        var said = inRepo(repo, Find(finalMessage)).ToList();
        return said.Count == 1 ? said : [];
    }

    /// <summary>Every GitHub pull request URL in the text, in order, once each.</summary>
    public static IReadOnlyList<PullRequestLink> Find(string? text)
        => string.IsNullOrEmpty(text)
            ? []
            : pullRequestUrl().Matches(text)
                .Select(x => new PullRequestLink($"{x.Groups["owner"].Value}/{x.Groups["name"].Value}", int.Parse(x.Groups["number"].Value), x.Value))
                .DistinctBy(x => (x.Repo.ToLowerInvariant(), x.Number))
                .ToList();

    private static IEnumerable<PullRequestLink> inRepo(string repo, IEnumerable<PullRequestLink> links)
        => links.Where(x => string.Equals(x.Repo, repo, StringComparison.OrdinalIgnoreCase)).DistinctBy(x => x.Number);

    [GeneratedRegex(@"https://github\.com/(?<owner>[A-Za-z0-9-]+)/(?<name>[A-Za-z0-9._-]+)/pull/(?<number>\d{1,9})\b")]
    private static partial Regex pullRequestUrl();
}
