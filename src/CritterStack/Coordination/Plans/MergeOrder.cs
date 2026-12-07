namespace CritterStack.Coordination.Plans;

/// <summary>An upstream node whose PR is still open, which a dependent's merge should follow.</summary>
/// <param name="Node">The node as the dependent's plan spells a reference to it: bare at home, <c>plan/node</c> across plans.</param>
/// <param name="Pr">Its open PR: the one it is landing, else its first open one.</param>
/// <param name="Repository">The upstream's repository, as its pill spells it, or null when it names none.</param>
public record MergeUpstream(string Node, int Pr, string Url, string? Repository);

/// <summary>Where a node's open PR stands in its plan's merge order, on every node a person owes a merge.</summary>
/// <param name="Rank">Its place among the plan's merges, 0 first: what the needs panel, the strip and anything else listing merges sort by.</param>
/// <param name="After">The nearest upstream nodes, in any plan, whose PRs are still open: merge those first. Empty when nothing upstream is.</param>
/// <param name="Words"><c>after #790 (weasel-tfm): this depends on it</c>, or null when <paramref name="After"/> is empty. What every view shows.</param>
public record MergeOrderView(int Rank, IReadOnlyList<MergeUpstream> After, string? Words);

/// <summary>
/// The order a plan's PRs should merge in (design #248 case 1.5, request 6e). Under manual review critterstack cannot stop a person merging out of order
/// on GitHub: weasel#792 (<c>weasel-deps</c>) merged ahead of weasel#790 (<c>weasel-tfm</c>), which it depends on, and made the TFM move conflict. So it
/// says the order: a node owing a merge carries <see cref="NodeStatusView.MergeOrder"/>, ranked upstream first, and naming what upstream is still open.
/// Pure, stamped in <see cref="PlanStatus.ForAll"/> after the stances, since the rank reads <see cref="NodeStatusView.Holds"/>.
/// </summary>
public static class MergeOrder
{
    /// <summary>How many upstream PRs a line names before it says how many more.</summary>
    public const int MaxNamed = 3;

    /// <summary>
    /// An upstream PR still to land: a not-done node with an open PR, or a done one still landing it. Done for its dependents, a node has
    /// nothing to land, and a done consume's open bump PR is its own business.
    /// </summary>
    public static (int Pr, string Url)? OpenPr(NodeStatusView view)
    {
        if (Landing.Done(view)) return null;
        var open = view.Landing is { } landing
            ? view.Prs?.FirstOrDefault(x => x.Number == landing.Pr && x.IsOpen)
            : view.Prs?.FirstOrDefault(x => x.IsOpen);
        return open is null ? null : (open.Number, open.Url);
    }

    /// <summary>
    /// The nearest upstream nodes (qualified keys) whose PRs are still open: a node with one stops the walk, a done one ends it, anything else is
    /// walked through, so a dependent two hops below an open PR still says so. An upstream whose open PR is one of the node's OWN open PRs (one PR
    /// closing both issues) is walked through as if it had none (critterstack#63). What a merge-when-green request waits on too (critterstack#39).
    /// </summary>
    public static IReadOnlyList<string> OpenUpstream(string key, IReadOnlyDictionary<string, NodeStatusView> views, IReadOnlyDictionary<string, string[]> deps)
    {
        var own = (views.GetValueOrDefault(key)?.Prs ?? []).Where(x => x.IsOpen).Select(x => x.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var todo = new Stack<string>((deps.GetValueOrDefault(key) ?? []).Reverse());
        while (todo.TryPop(out var dep))
        {
            if (!seen.Add(dep) || !views.TryGetValue(dep, out var upstream)) continue;
            if (OpenPr(upstream) is { } open && !own.Contains(open.Url)) found.Add(dep);
            else if (!Landing.Done(upstream))
            {
                foreach (var further in (deps.GetValueOrDefault(dep) ?? []).Reverse()) todo.Push(further);
            }
        }

        return found;
    }

    /// <summary>
    /// Stamps <see cref="NodeStatusView.MergeOrder"/> on every node that owes a <see cref="NodeNeeds.Merge"/>, keyed by qualified node key as
    /// <see cref="PlanStatus.ForAll"/> keeps them.
    /// </summary>
    /// <param name="deps">Each node's dependencies, resolved to qualified keys.</param>
    /// <param name="plans">Each plan's own nodes' keys in document order, and its repositories upstream first (<see cref="Plans.RepositoryOrder.For"/>).</param>
    /// <remarks>
    /// The rank is, in order: how deep the node sits under other open PRs (the longest chain of them upstream, so an upstream's PR always ranks ahead of
    /// its dependent's), the repository's place upstream first, what the node holds behind it, then the plan's own order. Depth is counted over open PRs
    /// only, never the whole graph: a merge with nothing open above it can go now, wherever it sits.
    /// </remarks>
    public static Dictionary<string, NodeStatusView> Stamp(IReadOnlyDictionary<string, NodeStatusView> views, IReadOnlyDictionary<string, string[]> deps,
        IReadOnlyList<(string Plan, IReadOnlyList<string> Keys, IReadOnlyList<string> RepositoryOrder)> plans)
    {
        var stamped = new Dictionary<string, NodeStatusView>(views);

        // The nearest open PRs upstream: a node with one stops the walk (its own line names what is above it), a done one ends it, anything else is
        // walked through, so a dependent two hops below an open PR still says so. An upstream whose open PR is one of the node's OWN open PRs
        // (one PR closing both issues) is walked through as if it had none (critterstack#63): a merge is never ordered after itself, and so one
        // PR never ranks below itself either.
        var afters = new Dictionary<string, IReadOnlyList<string>>();
        IReadOnlyList<string> afterOf(string key)
        {
            if (afters.TryGetValue(key, out var known)) return known;
            afters[key] = []; // a cycle guard: the handler refuses cycles, so this only covers a stale snapshot
            return afters[key] = OpenUpstream(key, views, deps);
        }

        var depths = new Dictionary<string, int>();
        int depthOf(string key)
        {
            if (depths.TryGetValue(key, out var known)) return known;
            depths[key] = 0;
            return depths[key] = afterOf(key).Select(x => depthOf(x) + 1).DefaultIfEmpty(0).Max();
        }

        foreach (var (plan, keys, repositoryOrder) in plans)
        {
            var merging = keys.Select((key, index) => (Key: key, Index: index))
                .Where(x => views.TryGetValue(x.Key, out var view) && view.Needs.Contains(NodeNeeds.Merge))
                .OrderBy(x => depthOf(x.Key))
                .ThenBy(x => repositoryRank(views[x.Key].Repository, repositoryOrder))
                .ThenByDescending(x => views[x.Key].Holds ?? 0)
                .ThenBy(x => x.Index)
                .Select(x => x.Key)
                .ToList();

            for (var rank = 0; rank < merging.Count; rank++)
            {
                var key = merging[rank];
                var after = afterOf(key)
                    .OrderBy(depthOf)
                    .ThenBy(x => OpenPr(views[x])!.Value.Pr)
                    .Select(x => upstreamOf(plan, x, views[x]))
                    .ToList();
                stamped[key] = views[key] with { MergeOrder = new MergeOrderView(rank, after, Words(after, views[key].Repository)) };
            }
        }

        return stamped;
    }

    /// <summary>
    /// <c>after #790 (weasel-tfm): this depends on it</c>; an upstream in another repository is named with it (<c>JasperFx/weasel#790</c>), since a bare
    /// number there is another repository's PR. Null when nothing upstream is open.
    /// </summary>
    public static string? Words(IReadOnlyList<MergeUpstream> after, string? repository)
    {
        if (after.Count == 0) return null;

        var named = after.Take(MaxNamed)
            .Select(x => $"{(x.Repository is { } other && !string.Equals(other, repository, StringComparison.OrdinalIgnoreCase) ? other : "")}#{x.Pr} ({x.Node})")
            .ToList();
        if (after.Count > MaxNamed) named.Add($"{after.Count - MaxNamed} more");

        var list = named.Count == 1 ? named[0] : $"{string.Join(", ", named.Take(named.Count - 1))} and {named[^1]}";
        return $"after {list}: this depends on {(after.Count == 1 ? "it" : "them")}";
    }

    private static MergeUpstream upstreamOf(string plan, string key, NodeStatusView view)
    {
        var (pr, url) = OpenPr(view)!.Value;
        return new MergeUpstream(spell(plan, key), pr, url, view.Repository);
    }

    private static int repositoryRank(string? repository, IReadOnlyList<string> order)
    {
        if (repository is null) return order.Count;
        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], repository, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return order.Count;
    }

    /// <summary>A key as the dependent's plan would write it: bare at home, qualified elsewhere.</summary>
    private static string spell(string plan, string key)
        => PlanRefs.Split(key) is var (owner, node) && owner == plan ? node : key;
}
