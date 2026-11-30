using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.Plans;

/// <summary>The order a plan's repositories read in (stoat#240): what <see cref="PlanStatusView.RepositoryOrder"/> carries, and what
/// <see cref="MergeOrder"/> ranks a plan's merges by.</summary>
public static class RepositoryOrder
{
    /// <summary>
    /// Every repository the plan's cards name, upstream first (stoat#240): a repository everything depends on (JasperFx) above the ones that take it (Marten), and those
    /// above theirs (Wolverine), so the bands read in the order work flows. The plan-level band (no repository) is not in the list: it always comes last.
    /// </summary>
    /// <remarks>
    /// An edge is a card in one repository depending on a card in another, the plan's own or a borrowed one, weighted by how many such dependencies there are, plus a
    /// registered repository's declared dependency or a package one publishes and another consumes. A real release plan has edges both ways (a JasperFx card
    /// waiting on a Wolverine verification), which put ten of <c>critter-stack-net11</c>'s twelve repositories in one cycle, so each pair is netted to its
    /// stronger direction and an exact tie says nothing. Then Kahn's algorithm, the repository with more repositories downstream first (so one nothing depends on
    /// sinks), then alphabetical. A cycle that survives netting is broken at the repository most upstream by weight among those left, so it never throws or
    /// drops a repository.
    /// </remarks>
    public static IReadOnlyList<string> For(IReadOnlyList<NodeStatusView> own, IReadOnlyList<NodeStatusView> borrowed, string plan, RepositoryRegistry repositories)
    {
        var repositoryOf = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var view in own) repositoryOf[PlanRefs.Qualify(plan, view.Id)] = view.Repository;
        foreach (var view in borrowed) repositoryOf[PlanRefs.Qualify(view.Plan is { Length: > 0 } home ? home : plan, view.Id)] = view.Repository;

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var repository in repositoryOf.Values)
        {
            if (repository is not null) names.TryAdd(repository, repository);
        }

        var weight = new Dictionary<(string Up, string Down), int>();
        void edge(string? upstream, string? downstream)
        {
            if (upstream is null || downstream is null || same(upstream, downstream)) return;
            if (!names.TryGetValue(upstream, out var up) || !names.TryGetValue(downstream, out var down)) return;
            weight[(up, down)] = weight.GetValueOrDefault((up, down)) + 1;
        }

        foreach (var view in own)
        {
            foreach (var dependency in view.DependsOn)
                edge(repositoryOf.GetValueOrDefault(PlanRefs.Resolve(plan, dependency)), view.Repository);
        }

        foreach (var record in names.Keys.Select(repositories.Find).Where(x => x is not null).Select(x => x!))
        {
            foreach (var upstream in record.DependsOn.Keys) edge(upstream, record.Slug);
            foreach (var other in repositories.All().Where(x => !same(x.Slug, record.Slug)))
            {
                if (record.Consumes.Any(p => other.Publishes.Contains(p, StringComparer.OrdinalIgnoreCase))) edge(other.Slug, record.Slug);
            }
        }

        // Each pair netted to its stronger direction.
        var above = names.Values.ToDictionary(x => x, x => weight
            .Where(w => w.Key.Down == x && w.Value > weight.GetValueOrDefault((x, w.Key.Up)))
            .Select(w => w.Key.Up).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        int downstream(string repository)
        {
            var seen = new HashSet<string>();
            var todo = new Stack<string>([repository]);
            while (todo.TryPop(out var at))
            {
                foreach (var (below, ups) in above)
                {
                    if (ups.Contains(at) && seen.Add(below)) todo.Push(below);
                }
            }

            return seen.Count;
        }

        var reach = names.Values.ToDictionary(x => x, downstream);
        var placed = new List<string>();
        var left = new HashSet<string>(names.Values);
        while (left.Count > 0)
        {
            var free = left.Where(x => !above[x].Overlaps(left)).OrderByDescending(x => reach[x]).ThenBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

            // Only a cycle netting left is still holding: break it at the one most upstream by weight among those left.
            free ??= left.OrderByDescending(x => weight.Where(w => w.Key.Up == x && left.Contains(w.Key.Down)).Sum(w => w.Value)
                                                - weight.Where(w => w.Key.Down == x && left.Contains(w.Key.Up)).Sum(w => w.Value))
                .ThenBy(x => x, StringComparer.OrdinalIgnoreCase).First();

            placed.Add(free);
            left.Remove(free);
        }

        return placed;
    }

    private static bool same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
