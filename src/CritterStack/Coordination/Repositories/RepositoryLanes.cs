using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Coordination.Repositories;

/// <summary>A run as a lane shows it. <c>Verdict</c> is passed / failed / orphaned / running.</summary>
/// <param name="Framework">The target framework it ran, when its unit tag or its command says one (<c>net11.0</c>): what tells apart
/// two runs of one suite (critterstack#50, #55). Null when neither says.</param>
/// <param name="Tag">Its <c>BOBCAT_RUN_TAG</c>, when it carried one: the plan node, gate step or unit it ran for (critterstack#55).</param>
public record LaneRunView(
    Guid RunId, string Suite, string? Branch, string Verdict, int? Passed, int? Failed,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string? Framework = null, string? Tag = null);

/// <summary>A run the console holds, with the repository it resolved to — the lanes' input.</summary>
public record RunSighting(string? RepositorySlug, LaneRunView Run);

/// <summary>An agent in a repository: the session, what it says it is doing, and what it holds.</summary>
public record LaneAgentView(
    string SessionId, string? Name, string State, string Provenance, string? Branch,
    string? Intent, string? Activity, DateTimeOffset? LastActivityAt, IReadOnlyList<SessionClaimView> Claims);

/// <summary>One plan item attributed to a repository, with whoever is on it and how they are doing.</summary>
public record LaneItemView(
    string Plan, string PlanColor, string Node, string Kind, string Title, string Status, bool Ready,
    string? Ref, string? ClaimedBy, string? ClaimHealth, string? ClaimSession, string? Note,
    IReadOnlyList<ClaimStepView>? Steps)
{
    /// <summary>What a person owes on it, the node's own <see cref="NodeStatusView.Needs"/>: the needs panel's words (critterstack#55).</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>Why it stands where it does, the node's own <see cref="NodeStatusView.StanceWhy"/>: "waits on p0-sdk", "ready for an agent to claim".</summary>
    public string? Why { get; init; }

    /// <summary>The node's open pull request, when it has one: what a "waiting on merge" item waits on (critterstack#55).</summary>
    public LanePrView? OpenPr { get; init; }
}

/// <summary>A pull request as a lane names it.</summary>
public record LanePrView(int Number, string Url);

/// <summary>
/// One repository's lane: who is in it, what every plan wants of it, and what it last ran.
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
    IReadOnlyList<RepositoryGate>? Gates = null)
{
    /// <summary>
    /// Issue nodes whose pull request is open and nobody holds: they wait on a merge, not on an agent (critterstack#55), so they are
    /// not <see cref="Ready"/>, which keeps what an agent is free to take.
    /// </summary>
    public IReadOnlyList<LaneItemView> Merging { get; init; } = [];

    /// <summary>The checks a person said may end cancelled or timed out without blocking a merge (critterstack#44).</summary>
    public IReadOnlyList<string> MayCancelChecks { get; init; } = [];

    /// <summary>The checks a person said may fail without blocking a merge or turning a branch red (critterstack#88).</summary>
    public IReadOnlyList<string> MayFailChecks { get; init; } = [];
}

/// <summary>Every lane, busiest first, plus the live agents no repository could be read for — shown
/// rather than dropped, because an agent the board cannot place is still an agent.</summary>
public record RepositoryLanesView(IReadOnlyList<RepositoryLaneView> Lanes, IReadOnlyList<LaneAgentView> Unplaced);

/// <summary>
/// The repository swimlanes — a pure derivation, like <see cref="PlanStatus"/> and <see cref="AgentRoster"/>, and built FROM them
/// rather than beside them: node status and readiness are <see cref="PlanStatus.ForAll"/>'s, steps are the claims' own, the
/// agents are the roster's, and a node belongs to a repository by <see cref="RepositoryAttribution"/> alone. So the lanes cannot
/// disagree with the plan page, the roster or the pills about anything.
/// </summary>
/// <remarks>
/// Everything joins on the canonical <c>owner/name</c>: a node's repository, a session's, a run's. A lane exists for any
/// repository that is registered, owns a plan item, has an agent in it, or ran a suite. Slices and gates name no repository and
/// appear in no lane.
/// </remarks>
public static partial class RepositoryLanes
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
                // An issue's open closing PR, or a pr node's own open PR (critterstack#69): either waits on a merge.
                var openPr = view.Kind is "issue" or "pr" && view.Prs?.FirstOrDefault(p => p.IsOpen && (view.OpenPrs is not { Count: > 0 } open || open.Contains(p.Number))) is { } pr
                    ? new LanePrView(pr.Number, pr.Url)
                    : null;
                // The title the card shows (critterstack#74, lib/nodeTitle.ts): the plan's own, else the one GitHub observed, else the id.
                var title = view.Title == node.Id && view.ObservedTitle is { Length: > 0 } observed ? observed.Trim() : view.Title;
                list(items, slug).Add(new LaneItemView(
                    plan.Slug, plan.Document.Color, node.Id, view.Kind, title, view.Status, view.Ready, view.Ref,
                    view.ClaimedBy, view.ClaimHealth, view.ClaimSession, view.Note, claim?.Steps)
                {
                    Needs = view.Needs, Why = view.StanceWhy, OpenPr = openPr
                });
            }
        }

        var agents = new Dictionary<string, List<LaneAgentView>>(StringComparer.OrdinalIgnoreCase);
        var unplaced = new List<LaneAgentView>();
        foreach (var session in roster.Sessions)
        {
            // A stopped session holding nothing is history, not a presence in the repository; nor is an idle one holding nothing
            // and quiet for more than a day (critterstack#55, the Agents page's fold from #50), so a lane only it made goes with it.
            if (session.State == SessionStates.Stopped && session.Claims.Count == 0) continue;
            if (AgentRoster.IsQuiet(session, now)) continue;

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
            var merging = laneItems.Where(i => !isWorked(i) && isMerging(i)).ToArray();
            var rest = laneItems.Where(i => !isWorked(i) && !isMerging(i)).ToArray();
            return new RepositoryLaneView(
                repositories.Find(slug)?.Slug ?? slug,
                repositories.Find(slug) is not null,
                (agents.GetValueOrDefault(slug) ?? []).OrderBy(a => presence(a.State)).ThenByDescending(a => a.LastActivityAt).ToArray(),
                working,
                rest.Where(i => i.Ready).ToArray(),
                rest.Where(i => !i.Ready).ToArray(),
                done.GetValueOrDefault(slug),
                recentRuns.GetValueOrDefault(slug) ?? [],
                repositories.Find(slug)?.Gates)
            {
                Merging = merging,
                MayCancelChecks = repositories.Find(slug)?.MayCancelChecks ?? [],
                MayFailChecks = repositories.Find(slug)?.MayFailChecks ?? []
            };
        });

        // What waits on a person first (critterstack#69: marten's one item waited on Jeremy near the bottom), then busiest first: someone
        // there, then work in hand, then work to pick up.
        var ordered = lanes
            .OrderByDescending(NeedsPerson)
            .ThenByDescending(l => l.Agents.Count(a => a.State != SessionStates.Stopped))
            .ThenByDescending(l => l.Working.Count)
            .ThenByDescending(l => l.Ready.Count)
            .ThenByDescending(l => l.Waiting.Count)
            .ThenBy(l => l.Slug, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new RepositoryLanesView(ordered, unplaced.OrderBy(a => presence(a.State)).ToArray());
    }

    /// <summary>Someone holds it, or it is observably in flight.</summary>
    private static bool isWorked(LaneItemView item) => item.ClaimedBy is not null || item.Status == "running";

    /// <summary>An issue or pr node whose pull request is open: what it waits on is a merge, never an agent (critterstack#55, #69).</summary>
    private static bool isMerging(LaneItemView item) => item.Kind is "issue" or "pr" && item.OpenPr is not null;

    /// <summary>Something in the lane waits on a person: any item whose <see cref="LaneItemView.Needs"/> is not empty.</summary>
    public static bool NeedsPerson(RepositoryLaneView lane)
        => lane.Working.Concat(lane.Ready).Concat(lane.Waiting).Concat(lane.Merging).Any(x => x.Needs.Count > 0);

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
        int? passed, int? failed, DateTimeOffset? startedAt, DateTimeOffset? finishedAt, string? command = null, string? tag = null,
        int? passedOnRetry = null, int? indeterminate = null)
        => new(runId, suite, branch,
            RunVerdicts.Of(finished, orphaned, exitCode, RunVerdicts.RanNothing(finished, orphaned, passed, failed, passedOnRetry, indeterminate)),
            passed, failed, startedAt, finishedAt, FrameworkOf(tag, command), tag is { Length: > 0 } ? tag : null);

    /// <summary>
    /// The target framework a run ran, from what it carries: a Bobcat Gate unit's tag ends <c>{project}.{framework}</c>; else the command's
    /// <c>-f</c> / <c>--framework</c>; else a <c>netN.N</c> word in it. Null when none says, never a guess.
    /// </summary>
    public static string? FrameworkOf(string? tag, string? command)
    {
        if (tag is { Length: > 0 } && FrameworkAtEnd().Match(tag) is { Success: true } unit) return unit.Groups[1].Value;
        if (command is not { Length: > 0 }) return null;
        if (FrameworkFlag().Match(command) is { Success: true } flag) return flag.Groups[1].Value;
        return FrameworkWord().Match(command) is { Success: true } word ? word.Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\.(net\d+\.\d+(?:-[a-z0-9]+)?)$")]
    private static partial System.Text.RegularExpressions.Regex FrameworkAtEnd();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:^|\s)(?:-f|--framework)[\s=]+(\S+)")]
    private static partial System.Text.RegularExpressions.Regex FrameworkFlag();

    [System.Text.RegularExpressions.GeneratedRegex(@"\bnet\d+\.\d+\b")]
    private static partial System.Text.RegularExpressions.Regex FrameworkWord();
}
