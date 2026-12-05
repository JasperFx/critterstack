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

        // A session's plans (critterstack#76), as the supervisor stream's plan filter ties them (#25): those it holds a claim in, those
        // its Bobcat runs were tagged for, and those it leads.
        var active = registry.All().Where(x => x.IsValid).ToList();
        var slugs = active.Select(x => x.Slug).ToHashSet(StringComparer.Ordinal);
        var sessionPlans = stores.Claims.All().Where(x => x.Session is not null).Select(x => (Session: x.Session!, x.Plan))
            .Concat(stores.Runs.All().Where(x => x is { Session: not null, Tag: not null }).Select(x => (Session: x.Session!, Plan: x.Tag!.Split('/')[0])))
            .Concat(active.Where(x => x.Document!.Lead is not null).Select(x => (Session: x.Document!.Lead!.Session, Plan: x.Slug)))
            .Where(x => slugs.Contains(x.Plan))
            .GroupBy(x => x.Session, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Plan).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);

        return AgentTimeline.Build(activity, stores.Progress, stores.Runs.All(), stores.Claims.All(), journals, stores.Sessions.All(),
            limit: Math.Clamp(limit ?? AgentTimeline.DefaultLimit, 1, 2000), prTitleOf: pr => stores.CheckCounts.LiveFor(pr)?.Title,
            activePlans: slugs, sessionPlans: sessionPlans);
    }
}
