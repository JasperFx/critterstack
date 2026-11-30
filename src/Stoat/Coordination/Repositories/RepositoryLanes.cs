using Stoat.Coordination.Sessions;

namespace Stoat.Coordination.Repositories;

/// <summary>A run as a lane shows it. <c>Verdict</c> is passed / failed / orphaned / running.</summary>
public record LaneRunView(
    Guid RunId, string Suite, string? Branch, string Verdict, int? Passed, int? Failed,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt);

/// <summary>A run the console holds, with the repository it resolved to (stoat#64) — the lanes' input.</summary>
public record RunSighting(string? RepositorySlug, LaneRunView Run);

/// <summary>An agent in a repository: the session, what it says it is doing, and what it holds.</summary>
public record LaneAgentView(
    string SessionId, string? Name, string State, string Provenance, string? Branch,
    string? Intent, string? Activity, DateTimeOffset? LastActivityAt, IReadOnlyList<SessionClaimView> Claims);

/// <summary>One plan item attributed to a repository, with whoever is on it and how they are doing.</summary>
public record LaneItemView(
    string Plan, string PlanColor, string Node, string Kind, string Title, string Status, bool Ready,
    string? Ref, string? ClaimedBy, string? ClaimHealth, string? ClaimSession, string? Note,
    IReadOnlyList<ClaimStepView>? Steps);

/// <summary>
/// One repository's lane (stoat#74): who is in it, what every plan wants of it, and what it last ran.
/// Items are split by where they stand — being worked, ready, waiting — and finished ones are only
/// counted, because a lane is for what is still to do.
/// </summary>
public record RepositoryLaneView(
    string Slug,
    bool Registered,
    IReadOnlyList<LaneAgentView> Agents,
    IReadOnlyList<LaneItemView> Working,
    IReadOnlyList<LaneItemView> Ready,
    IReadOnlyList<LaneItemView> Waiting,
    int Done,
    IReadOnlyList<LaneRunView> Runs,
    IReadOnlyList<RepositoryGate>? Gates = null);

/// <summary>Every lane, busiest first, plus the live agents no repository could be read for — shown
/// rather than dropped, because an agent the board cannot place is still an agent.</summary>
public record RepositoryLanesView(IReadOnlyList<RepositoryLaneView> Lanes, IReadOnlyList<LaneAgentView> Unplaced);

/// <summary>
/// The repository swimlanes (stoat#74) — a pure derivation, like <see cref="PlanStatus"/> and
/// <see cref="AgentRoster"/>, and built FROM them rather than beside them: node status and readiness
/// are <see cref="PlanStatus.ForAll"/>'s, claim health and steps are the roster's, and a node
/// belongs to a repository by <see cref="RepositoryAttribution"/> alone. So the lanes cannot
/// disagree with the plan page, the roster or #70's pills about anything.
/// </summary>
/// <remarks>
/// Everything joins on the canonical <c>owner/name</c> (stoat#64): a node's repository, a
/// session's, a run's. A lane exists for any repository that is registered, owns a plan item, has
/// an agent in it, or ran a suite. Slices and gates name no repository and appear in no lane.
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
        var roster = AgentRoster.For(plans, stores, now);

        // The roster's view of every live claim, linked or not — where the steps live.
        var claims = roster.Sessions.SelectMany(s => s.Claims).Concat(roster.UnlinkedClaims)
            .GroupBy(c => (c.Plan, c.Node))
            .ToDictionary(g => g.Key, g => g.First());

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

                var claim = claims.GetValueOrDefault((plan.Slug, node.Id));
                list(items, slug).Add(new LaneItemView(
                    plan.Slug, plan.Document.Color, node.Id, view.Kind, view.Title, view.Status, view.Ready, view.Ref,
                    view.ClaimedBy, view.ClaimHealth, view.ClaimSession, view.Note, claim?.Steps));
            }
        }

        var agents = new Dictionary<string, List<LaneAgentView>>(StringComparer.OrdinalIgnoreCase);
        var unplaced = new List<LaneAgentView>();
        foreach (var session in roster.Sessions)
        {
            // A stopped session holding nothing is history, not a presence in the repository.
            if (session.State == SessionStates.Stopped && session.Claims.Count == 0) continue;

            var agent = new LaneAgentView(
                session.SessionId, session.Declaration?.Agent ?? session.Name, session.State, session.Provenance,
                session.Branch, session.Declaration?.Intent, session.Declaration?.Activity, session.LastActivityAt,
                session.Claims);

            if (session.Repository is { } slug) list(agents, slug).Add(agent);
            else unplaced.Add(agent);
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
            .Concat(items.Keys).Concat(done.Keys).Concat(agents.Keys).Concat(recentRuns.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var lanes = slugs.Select(slug =>
        {
            var laneItems = items.GetValueOrDefault(slug) ?? [];
            var working = laneItems.Where(isWorked).ToArray();
            return new RepositoryLaneView(
                repositories.Find(slug)?.Slug ?? slug,
                repositories.Find(slug) is not null,
                (agents.GetValueOrDefault(slug) ?? []).OrderBy(a => presence(a.State)).ThenByDescending(a => a.LastActivityAt).ToArray(),
                working,
                laneItems.Where(i => !isWorked(i) && i.Ready).ToArray(),
                laneItems.Where(i => !isWorked(i) && !i.Ready).ToArray(),
                done.GetValueOrDefault(slug),
                recentRuns.GetValueOrDefault(slug) ?? [],
                repositories.Find(slug)?.Gates);
        });

        // Busiest first: someone there, then work in hand, then work to pick up.
        var ordered = lanes
            .OrderByDescending(l => l.Agents.Count(a => a.State != SessionStates.Stopped))
            .ThenByDescending(l => l.Working.Count)
            .ThenByDescending(l => l.Ready.Count)
            .ThenByDescending(l => l.Waiting.Count)
            .ThenBy(l => l.Slug, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new RepositoryLanesView(ordered, unplaced.OrderBy(a => presence(a.State)).ToArray());
    }

    /// <summary>Someone holds it, or it is observably in flight.</summary>
    private static bool isWorked(LaneItemView item) => item.ClaimedBy is not null || item.Status == "running";

    private static int presence(string state) => state switch
    {
        SessionStates.Running => 0,
        SessionStates.AwaitingInput => 1,
        SessionStates.Idle => 2,
        SessionStates.Unknown => 3,
        _ => 4
    };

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
