using Stoat.Coordination.GitHub;
using Stoat.Coordination.Memories;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Wolverine.Http;

namespace Stoat.Coordination;

/// <summary>
/// One node, zoomed in (stoat#139): the plan page's and ready board's node modal, and the <c>get_node</c> MCP tool's
/// twin. Two reads on purpose: the detail answers from the store at once, and the GitHub prose, which costs a GitHub
/// request or two, fills in after.
/// Concrete nullable returns are Wolverine's 200-or-404, as for the plan reads beside them.
/// </summary>
public static class NodeDetailEndpoints
{
    /// <summary>Everything Stoat knows about one node: its card's view, why it is or is not ready, its claim, questions,
    /// notes, findings, gate runs, the runner's callouts, its Activity lines, its neighbours and what to recall.
    /// 404 for no such plan or node, or a plan with document errors.</summary>
    [WolverineGet("/api/plans/{slug}/nodes/{id}")]
    public static Task<NodeDetailView?> Detail(
        string slug, string id, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store,
        PlanRunnerRegistry runners, IMemoryReader memories, CancellationToken ct)
        => NodeDetails.LoadAsync(slug, id, plans, observations, store, runners, memories, ct);

    /// <summary>The GitHub text the node is about: the issue's body, labels and recent comments, and each PR's
    /// description, diff stat and checks, a failing one with its log tail. Cached for a minute; <c>?refresh=true</c>
    /// asks GitHub again. 404 for no such node; a node with nothing to read says why in <c>unavailable</c>.</summary>
    [WolverineGet("/api/plans/{slug}/nodes/{id}/github")]
    public static Task<NodeGitHubView?> GitHub(
        string slug, string id, bool? refresh, IPlanReader plans, NodeGitHubReader reader, CancellationToken ct)
        => NodeDetails.LoadGitHubAsync(slug, id, plans, reader, refresh ?? false, ct);
}
