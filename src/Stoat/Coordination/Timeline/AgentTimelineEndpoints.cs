using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Progress;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Sessions;
using Wolverine.Http;

namespace Stoat.Coordination.Timeline;

/// <summary><c>GET /api/timeline</c>: the Timeline page (critterstack#52), newest first.</summary>
public static class AgentTimelineEndpoints
{
    [WolverineGet("/api/timeline")]
    public static async Task<IReadOnlyList<AgentTimelineLine>> Get(
        int? limit, IPlanReader plans, IObservationReader observations, IDocumentSessionFactory store, CancellationToken ct)
    {
        var registry = await plans.LoadAsync(ct);
        var stores = await observations.LoadAsync(ct);

        var activity = new List<PlanActivity>();
        foreach (var plan in registry.All().Where(x => x.IsValid))
        {
            var nodes = plan.Document!.Nodes;
            var entries = await PlanTimeline.LoadAsync(store, plan.Slug, nodes, PlanTimeline.DefaultLimit, ct);
            var repositories = nodes.ToDictionary(x => x.Id, x => RepositoryAttribution.For(x, stores.Repositories), StringComparer.Ordinal);
            activity.Add(new PlanActivity(plan.Slug, entries, repositories));
        }

        await using var session = store.QuerySession();
        var journals = await session.Query<SessionJournal>().ToListAsync(ct);

        return AgentTimeline.Build(activity, stores.Progress, stores.Runs.All(), stores.Claims.All(), journals, stores.Sessions.All(),
            limit: Math.Clamp(limit ?? AgentTimeline.DefaultLimit, 1, 2000));
    }
}
