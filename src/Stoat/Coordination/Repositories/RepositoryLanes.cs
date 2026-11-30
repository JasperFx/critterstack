using Stoat.Coordination.Claims;

namespace Stoat.Coordination.Repositories;

/// <summary>A run as a lane shows it. <c>Verdict</c> is passed / failed / orphaned / running.</summary>
public record LaneRunView(
    Guid RunId, string Suite, string? Branch, string Verdict, int? Passed, int? Failed,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A run the console holds, with the repository it resolved to (stoat#64) — the lanes' input.</summary>
public record RunSighting(string? RepositorySlug, LaneRunView Run);

/// <summary>One plan item attributed to a repository, with whoever holds it and the steps they declared.</summary>
public record LaneItemView(
    string Plan, string PlanColor, string Node, string Kind, string Title, string Status, bool Ready,
    string? Ref, string? ClaimedBy, string? ClaimSession, string? Note,
    IReadOnlyList<ClaimStepView>? Steps);

/// <summary>
/// One repository's lane (stoat#74): what every plan wants of it, and what it last ran.
/// Items are split by where they stand — being worked, ready, waiting — and finished ones are only
/// counted, because a lane is for what is still to do.
/// </summary>
public record RepositoryLaneView(
    string Slug,
    bool Registered,
    IReadOnlyList<LaneItemView> Working,
    IReadOnlyList<LaneItemView> Ready,
    IReadOnlyList<LaneItemView> Waiting,
    int Done,
    IReadOnlyList<LaneRunView> Runs,
    IReadOnlyList<RepositoryGate>? Gates = null);

/// <summary>Every lane, busiest first.</summary>
public record RepositoryLanesView(IReadOnlyList<RepositoryLaneView> Lanes);

/// <summary>
/// The repository swimlanes (stoat#74) — a pure derivation, like <see cref="PlanStatus"/>, and built FROM it rather than beside
/// it: node status and readiness are <see cref="PlanStatus.ForAll"/>'s, steps are the claims' own, and a node belongs to a
/// repository by <see cref="RepositoryAttribution"/> alone. So the lanes cannot disagree with the plan page or #70's pills.
/// </summary>
/// <remarks>
/// Everything joins on the canonical <c>owner/name</c> (stoat#64): a node's repository and a run's. A lane exists for any
/// repository that is registered, owns a plan item, or ran a suite. Slices and gates name no repository and appear in no lane.
/// </remarks>
public static class RepositoryLanes
{
    /// <summary>Runs per lane — the recent ones; the run board has the rest.</summary>
    public const int RunsPerLane = 5;

    public static RepositoryLanesView For(
        PlanRegistry plans, ObservationStores stores, RepositoryRegistry repositories,
        IEnumerable<RunSighting> runs, DateTimeOffset now)
    {
        var statuses = PlanStatus.ForAll(plans, stores);

        var items = new Dictionary<string, List<LaneItemView>>(StringComparer.OrdinalIgnoreCase);
        var done = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var plan in plans.All().Where(p => p.IsValid))
        {
            if (!statuses.TryGetValue(plan.Slug, out var status)) continue;
            var byId = status.Nodes.ToDictionary(n => n.Id);

            foreach (var node in plan.Document!.Nodes)
            {
                if (RepositoryAttribution.For(node, repositories) is not { } slug) continue;
                var view = byId[node.Id];

                if (view.Status == "done")
                {
                    done[slug] = done.GetValueOrDefault(slug) + 1;
                    continue;
                }

                var claim = stores.Claims.Find(plan.Slug, node.Id);
                list(items, slug).Add(new LaneItemView(
                    plan.Slug, plan.Document.Color, node.Id, view.Kind, view.Title, view.Status, view.Ready, view.Ref,
                    view.ClaimedBy, view.ClaimSession, view.Note, claim is null ? null : ClaimStepViews.For(claim, stores, now)));
            }
        }

        var recentRuns = runs
            .Where(r => r.RepositorySlug is not null)
            .GroupBy(r => r.RepositorySlug!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<LaneRunView>)g.Select(r => r.Run)
                    .OrderByDescending(r => r.StartedAt ?? DateTimeOffset.MinValue)
                    .Take(RunsPerLane)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var slugs = repositories.All().Select(r => r.Slug)
            .Concat(items.Keys).Concat(done.Keys).Concat(recentRuns.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var lanes = slugs.Select(slug =>
        {
            var laneItems = items.GetValueOrDefault(slug) ?? [];
            var working = laneItems.Where(isWorked).ToArray();
            return new RepositoryLaneView(
                repositories.Find(slug)?.Slug ?? slug,
                repositories.Find(slug) is not null,
                working,
                laneItems.Where(i => !isWorked(i) && i.Ready).ToArray(),
                laneItems.Where(i => !isWorked(i) && !i.Ready).ToArray(),
                done.GetValueOrDefault(slug),
                recentRuns.GetValueOrDefault(slug) ?? [],
                repositories.Find(slug)?.Gates);
        });

        // Busiest first: work in hand, then work to pick up.
        var ordered = lanes
            .OrderByDescending(l => l.Working.Count)
            .ThenByDescending(l => l.Ready.Count)
            .ThenByDescending(l => l.Waiting.Count)
            .ThenBy(l => l.Slug, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new RepositoryLanesView(ordered);
    }

    /// <summary>Someone holds it, or it is observably in flight.</summary>
    private static bool isWorked(LaneItemView item) => item.ClaimedBy is not null || item.Status == "running";

    private static List<T> list<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<T>();
        return list;
    }

    /// <summary>A console run, reduced to what a lane shows.</summary>
    public static LaneRunView Verdict(
        Guid runId, string suite, string? branch, bool finished, bool orphaned, int? exitCode,
        int? passed, int? failed, DateTimeOffset? startedAt, DateTimeOffset? finishedAt)
        => new(runId, suite, branch,
            orphaned ? "orphaned" : !finished ? "running" : exitCode == 0 ? "passed" : "failed",
            passed, failed, startedAt, finishedAt);
}
