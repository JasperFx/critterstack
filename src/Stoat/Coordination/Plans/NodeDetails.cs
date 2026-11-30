using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Memories;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Repositories;

namespace Stoat.Coordination.Plans;

/// <summary>A node on the other end of an edge (stoat#139): enough to name it and say where it stands, and to zoom to it.</summary>
/// <param name="Landing">A done neighbour's PR still landing (stoat#261): not done for what depends on it.</param>
public record NodeNeighbour(string Plan, string Id, string Title, string Kind, string Status, bool Ready, NodeLanding? Landing = null);

/// <summary>
/// The node's latest claim (stoat#139), live or not: who took it and when, the session it named, its lease, the
/// holder's last word and its steps. <see cref="Live"/> false is the claim that WAS on it: released, or its lease ran
/// out because its agent stopped renewing.
/// </summary>
public record NodeClaimDetail(
    string Agent, DateTimeOffset ClaimedAt, DateTimeOffset ExpiresAt, DateTimeOffset LastActivityAt, bool Live, bool Released,
    string? Session, string? Note, IReadOnlyList<ClaimStep> Steps);

/// <summary>
/// What the plan's resident runner says about this node (stoat#139), from its last report: whether an agent of it is
/// running the node now, the callouts about the node (each with what to do), and the way back into the agent's own
/// context when a callout carries one. A runner that is not connected reports nothing current, as on the plan page.
/// </summary>
public record NodeRunnerDetail(
    string RunnerId, string State, bool Connected, bool Running, IReadOnlyList<PlanRunnerCallout> Callouts, AgentResume? Resume);

/// <summary>A memory an agent starting this node would want, by title (stoat#139): <c>get_memory</c> reads it whole.</summary>
public record NodeMemory(string MemoryId, string Title, string Scope, string Kind, DateTimeOffset UpdatedAt);

/// <summary>What an agent starting the node should already know (stoat#139): its repository's notes, and the memories
/// filed under the plan and that repository, newest first.</summary>
public record NodeRecall(string? Repository, IReadOnlyList<RepositoryNote> RepositoryNotes, IReadOnlyList<NodeMemory> Memories);

/// <summary>
/// One node, zoomed in (stoat#139): everything Stoat knows about it in one read. <see cref="Node"/> is the card's own
/// view, exactly what <c>/status</c> serves for it, so the zoom never disagrees with the card; the rest is what the card
/// has no room for. GitHub's prose (the issue body, PR descriptions, failing check logs) is NOT here: it is fetched on
/// demand by <c>GET /api/plans/{slug}/nodes/{id}/github</c>, so this answers from the store at once.
/// </summary>
/// <param name="Readiness">Why the node is or is not ready, in words: "ready", "waiting on `a`, `b`", "awaiting a
/// go-ahead", "running now".</param>
/// <param name="Url">Where the node's binding lives (the issue, PR or package page), or null.</param>
/// <param name="DependsOn">What it waits on, across plans.</param>
/// <param name="Unblocks">The nodes that depend on it directly, across plans (the card's leverage counts them transitively).</param>
/// <param name="Questions">What the holder asked, oldest first, answered and open (stoat#114).</param>
/// <param name="Notes">Every note a person left on it, oldest first (stoat#119).</param>
/// <param name="GateRuns">A test-run gate's <c>stoat gate exec</c> runs, newest first (stoat#98).</param>
/// <param name="Timeline">This node's lines of the plan's Activity, newest first.</param>
public record NodeDetailView(
    NodeStatusView Node,
    string Readiness,
    string? Url,
    string? Brief,
    string? Repository,
    IReadOnlyList<NodeNeighbour> DependsOn,
    IReadOnlyList<NodeNeighbour> Unblocks,
    NodeClaimDetail? Claim,
    IReadOnlyList<ClaimQuestion> Questions,
    IReadOnlyList<PlanNote> Notes,
    IReadOnlyList<GateRun> GateRuns,
    NodeRunnerDetail? Runner,
    IReadOnlyList<TimelineEntry> Timeline,
    NodeRecall Recall);

/// <summary>
/// The node detail (stoat#139): <c>GET /api/plans/{slug}/nodes/{id}</c> and the <c>get_node</c> MCP tool, one read
/// for a person and an agent alike. <see cref="Build"/> is pure over what <see cref="LoadAsync"/> reads, and reads
/// nothing that decides a status: the node's own view comes from <see cref="PlanStatus.ForAll"/>, as everywhere.
/// </summary>
public static class NodeDetails
{
    /// <summary>How many of a node's Activity lines the detail carries.</summary>
    public const int TimelineLimit = 100;

    /// <summary>How many memories the recall carries per scope.</summary>
    public const int MemoriesPerScope = 5;

    /// <summary>
    /// Load and build one node's detail. Null when there is no such plan, the plan has document errors (there is no DAG
    /// to read a node from), or it has no such node.
    /// </summary>
    public static async Task<NodeDetailView?> LoadAsync(
        string slug, string id, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        PlanRunnerRegistry? runners, IMemoryReader? memories, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var plan = registry.Find(slug);
        var node = plan?.Document?.FindNode(id);
        if (plan is null || node is null) return null;

        var stores = await observations.LoadAsync(ct);
        // The zoom lists every failing test of a red gate (stoat#269), where a card carries five: the same derivation, a longer list.
        var statuses = PlanStatus.ForAll(registry, stores with { FailingTests = stores.FailingTests.Unbounded() });

        // Only this node's streams, plus the plan's own: the timeline's lines about other nodes are dropped below.
        var timeline = await PlanTimeline.LoadAsync(store, slug, [node], int.MaxValue, ct);

        var repository = RepositoryAttribution.For(node, stores.Repositories) ?? node.Repo;
        var recalled = new List<MemoryRecord>();
        if (memories is not null)
        {
            recalled.AddRange(await memories.ListAsync(new MemoryFilter(MemoryScope.Plan(slug), PageSize: MemoriesPerScope), ct));
            if (repository is not null)
            {
                recalled.AddRange(await memories.ListAsync(new MemoryFilter(MemoryScope.Repository(repository), PageSize: MemoriesPerScope), ct));
            }
        }

        var runner = runners?.All().Where(x => x.Plan == slug)
            .OrderByDescending(x => x.Connected).ThenByDescending(x => x.RegisteredAt).FirstOrDefault();

        return Build(registry, statuses, stores, slug, id, timeline, runner, recalled);
    }

    /// <summary>
    /// The GitHub text the node is about (stoat#139), through <paramref name="reader"/>'s cache: an issue node's issue
    /// and its closing PRs, a pr node's PR. Null when there is no such plan or node; a node with nothing on GitHub to
    /// read answers with <see cref="NodeGitHubView.Unavailable"/> saying why.
    /// </summary>
    public static async Task<NodeGitHubView?> LoadGitHubAsync(
        string slug, string id, IPlanReader plans, NodeGitHubReader reader, bool refresh, CancellationToken ct)
    {
        var node = (await plans.LoadAsync(ct)).Find(slug)?.Document?.FindNode(id);
        if (node is null) return null;

        var number = node.Kind switch
        {
            PlanNodeKind.Issue => node.Issue,
            PlanNodeKind.PullRequest => node.PullRequest,
            _ => null
        };

        if (node.Kind is not (PlanNodeKind.Issue or PlanNodeKind.PullRequest))
        {
            return new NodeGitHubView(null, null, [], null, $"a {PlanWire.ToWire(node.Kind)} node has no issue or pull request on GitHub");
        }

        if (number is null || node.Repo is null)
        {
            return new NodeGitHubView(null, null, [], null, "not bound to GitHub yet: bind_plan_node, or the card's ✎, gives it a number");
        }

        return await reader.ReadAsync(node.Repo, number.Value, refresh, ct);
    }

    /// <summary>The detail, from a snapshot. Null for a plan or node that is not in <paramref name="statuses"/>.</summary>
    public static NodeDetailView? Build(
        PlanRegistry registry,
        IReadOnlyDictionary<string, PlanStatusView> statuses,
        ObservationStores stores,
        string slug,
        string id,
        IReadOnlyList<TimelineEntry> timeline,
        PlanRunnerView? runner,
        IReadOnlyList<MemoryRecord> memories)
    {
        if (!statuses.TryGetValue(slug, out var status)) return null;
        var view = status.Nodes.FirstOrDefault(x => x.Id == id);
        var plan = registry.Find(slug);
        var node = plan?.Document?.FindNode(id);
        if (view is null || node is null) return null;

        var views = statuses.Values.SelectMany(x => x.Nodes).ToDictionary(x => PlanRefs.Qualify(x.Plan, x.Id));
        NodeNeighbour neighbour(NodeStatusView x) => new(x.Plan, x.Id, x.Title, x.Kind, x.Status, x.Ready, x.Landing);

        var dependsOn = node.DependsOn
            .Select(d => views.GetValueOrDefault(PlanRefs.Resolve(slug, d)))
            .OfType<NodeStatusView>()
            .Select(neighbour)
            .ToList();

        var key = PlanRefs.Qualify(slug, id);
        var unblocks = registry.All().Where(x => x.IsValid)
            .SelectMany(p => p.Document!.Nodes
                .Where(n => n.DependsOn.Any(d => PlanRefs.Resolve(p.Slug, d) == key))
                .Select(n => views.GetValueOrDefault(PlanRefs.Qualify(p.Slug, n.Id))))
            .OfType<NodeStatusView>()
            .Select(neighbour)
            .ToList();

        var latest = stores.Claims.Latest(slug, id);
        var now = DateTimeOffset.UtcNow;
        var claim = latest is null
            ? null
            : new NodeClaimDetail(latest.Agent, latest.ClaimedAt, latest.ExpiresAt, latest.ActivityAt(), latest.IsLiveAt(now),
                latest.Released, latest.Session, latest.Note, latest.Steps);

        var gateRuns = stores.Gates.For(slug, id)?.Runs.Values.OrderByDescending(x => x.StartedAt).ToList() ?? [];

        NodeRunnerDetail? runnerDetail = null;
        if (runner is not null)
        {
            var callouts = runner.Connected ? runner.Callouts.Where(x => x.Node == id).ToList() : [];
            runnerDetail = new NodeRunnerDetail(runner.RunnerId, runner.State, runner.Connected,
                runner.Connected && runner.Running.Contains(id), callouts, callouts.Select(x => x.Resume).FirstOrDefault(x => x is not null));
        }

        var repository = RepositoryAttribution.For(node, stores.Repositories) ?? node.Repo;
        var recall = new NodeRecall(
            repository,
            repository is null ? [] : stores.Repositories.Find(repository)?.Notes ?? [],
            memories.Where(x => !x.Archived)
                .DistinctBy(x => x.MemoryId)
                .OrderByDescending(x => x.UpdatedAt)
                .Select(x => new NodeMemory(x.MemoryId, x.Title, x.ScopePath, x.Kind.ToString().ToLowerInvariant(), x.UpdatedAt))
                .ToList());

        return new NodeDetailView(
            view,
            Readiness(view, dependsOn),
            UrlOf(view),
            node.Brief,
            repository,
            dependsOn,
            unblocks,
            claim,
            latest?.Questions ?? [],
            plan!.Document!.Notes.Where(x => x.NodeId == id).ToList(),
            gateRuns,
            runnerDetail,
            timeline.Where(x => x.Node == id).Take(TimelineLimit).ToList(),
            recall);
    }

    /// <summary>
    /// Why the node is or is not ready, in words (stoat#139): the card's "ready" badge with its reason. Presentation over
    /// the derived status, in the derivation's own order: what the node is, then what it waits on, then what a person or a
    /// runner holds it for.
    /// </summary>
    public static string Readiness(NodeStatusView view, IReadOnlyList<NodeNeighbour> dependsOn)
    {
        switch (view.Status)
        {
            case "done" when view.Landing is { } landing: return $"done, {Landing.Words(landing)}: what depends on it waits until that PR merges or a person closes it";
            case "done": return "done";
            case "missing": return "missing: its reference points at nothing, so the plan needs fixing";
            case "running": return "running now";
            case "findings": return view.Kind == "test-run-gate" ? "waiting on a person to decide the findings on its red" : "waiting on a person to decide the review's findings";
            case "fixing": return view.Detail is { Length: > 0 } detail ? $"fixing: {detail}" : "fixing";
        }

        // A done dependency still landing its PR (stoat#261) is waited on too, and says so.
        var waiting = dependsOn.Where(x => x.Status != "done" || x.Landing is not null)
            .Select(x => $"`{(x.Plan == view.Plan ? x.Id : $"{x.Plan}/{x.Id}")}`{(x.Landing is { } landing ? $" ({Landing.Words(landing)})" : "")}")
            .ToList();
        // A dependency the snapshot could not resolve (a plan that is not loaded) is never done, and has no neighbour.
        var unresolved = view.DependsOn.Count - dependsOn.Count;
        if (waiting.Count > 0 || unresolved > 0)
        {
            var names = waiting.ToList();
            if (unresolved > 0) names.Add(unresolved == 1 ? "a node that is not loaded" : $"{unresolved} nodes that are not loaded");
            return $"waiting on {string.Join(", ", names)}";
        }

        if (!view.Ready) return view.Status;
        if (view.WaitingOn is { Count: > 0 } resources) return $"ready, held back until {string.Join(", ", resources)} has room";
        if (view.ClaimedBy is { } agent) return $"ready, and {agent} holds it";
        if (view.Kind == "issue" && view.ApprovedForAgents is null && view.Approvable) return "ready, awaiting a go-ahead";
        // Why the plan's runner is or is not launching it (stoat#176): paused, a full slot, no runner attached.
        if (view.Launch is { } launch) return launch.Detail;
        return "ready";
    }

    /// <summary>Where the node's binding lives: GitHub for an issue or a PR (its /issues/ URL redirects to a PR), the
    /// package page for a publish. The plan page's <c>externalLink</c> is the same rule.</summary>
    public static string? UrlOf(NodeStatusView view)
    {
        if (view.Ref is not { } reference) return null;
        if (view.Kind is "issue" or "pr" && reference.Split('#') is [var repo, var number]) return $"https://github.com/{repo}/issues/{number}";
        if (view.Kind == "publish" && reference.StartsWith("nuget.org/", StringComparison.Ordinal)) return $"https://www.nuget.org/packages/{reference["nuget.org/".Length..]}";
        if (view.Kind == "publish" && reference.StartsWith("npmjs.org/", StringComparison.Ordinal)) return $"https://www.npmjs.com/package/{reference["npmjs.org/".Length..]}";
        return null;
    }
}
