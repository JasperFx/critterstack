namespace Stoat.Coordination.Repositories;

/// <summary>
/// Which repository a plan node belongs to, in the canonical <c>owner/name</c> (stoat#64) — the one
/// rule the per-repository views (#70's pills, #74's lanes) count through, so they cannot disagree.
/// </summary>
/// <remarks>
/// Attribution is only as strong as what the node says:
/// <list type="bullet">
/// <item><b>issue, pr, consume</b> nodes name their repository outright.</item>
/// <item><b>publish</b> nodes name a package, not a repository — they attribute to the ONE registered
/// repository whose declared <c>publishes</c> includes it. None, or several, is unattributed: two
/// repositories claiming one package is a conflict to surface, not a tie to break.</item>
/// <item><b>slice</b> and <b>test-run-gate</b> nodes name no repository, and are plan-level.</item>
/// </list>
/// </remarks>
public static class RepositoryAttribution
{
    public static string? For(PlanNode node, RepositoryRegistry repositories)
    {
        switch (node.Kind)
        {
            case PlanNodeKind.Issue:
            case PlanNodeKind.PullRequest:
            case PlanNodeKind.Consume:
                return node.Repo;

            // A publish that names its repository (stoat#217) is that repository's, whatever is registered.
            case PlanNodeKind.Publish when node.Repo is not null:
                return node.Repo;

            case PlanNodeKind.Publish when node.Package is { } package:
                var publishers = repositories.All()
                    .Where(r => !r.Archived && r.Publishes.Contains(package, StringComparer.OrdinalIgnoreCase))
                    .Select(r => r.Slug)
                    .ToArray();
                return publishers.Length == 1 ? publishers[0] : null;

            default:
                return null;
        }
    }

    /// <summary>
    /// Every node of a plan with its repository, one spelling per repository: the first the plan uses. Case never splits a repository, and
    /// <see cref="For"/> hands a node's own spelling back, so without this a card could name its repository differently from its pill (stoat#210).
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ForPlan(PlanDocument document, RepositoryRegistry repositories)
    {
        var spellings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string? spelled(string? slug)
        {
            if (slug is null) return null;
            spellings.TryAdd(slug, slug);
            return spellings[slug];
        }

        return document.Nodes.ToDictionary(x => x.Id, x => spelled(For(x, repositories)));
    }
}
