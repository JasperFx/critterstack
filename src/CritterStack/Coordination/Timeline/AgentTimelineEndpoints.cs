using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Progress;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;
using Wolverine.Http;

namespace CritterStack.Coordination.Timeline;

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
            limit: Math.Clamp(limit ?? AgentTimeline.DefaultLimit, 1, 2000), prTitleOf: pr => stores.CheckCounts.LiveFor(pr)?.Title);
    }
}
