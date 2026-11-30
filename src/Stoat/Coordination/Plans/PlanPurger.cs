using Stoat.Coordination.Claims;
using Stoat.Coordination.Observations;

namespace Stoat.Coordination.Plans;

/// <summary>
/// What is left of a purged plan: its slug, so the plans directory cannot bring it back (stoat#96).
/// The directory import seeds only a plan the store has never had, and after a purge the store has
/// no record of it, so without this a plan file left in <c>Stoat:PlansPath</c> would return on the
/// next restart. An explicit import or <c>create_plan</c> of the same slug is not stopped: making a
/// plan on purpose IS the act.
/// </summary>
public class PurgedPlan
{
    public string Id { get; set; } = null!;
    public string Title { get; set; } = null!;
    public string By { get; set; } = null!;
    public DateTimeOffset PurgedAt { get; set; }

    /// <summary>Where its YAML was written before anything was deleted.</summary>
    public string? ExportPath { get; set; }
}

/// <summary>What a purge did, or why it did nothing.</summary>
public record PlanPurgeResult(
    string Slug,
    IReadOnlyList<string> Errors,
    string? ExportPath = null,
    string? Yaml = null,
    int StreamsDeleted = 0,
    bool NotFound = false)
{
    public bool Succeeded => Errors.Count == 0 && !NotFound;
}

/// <summary>
/// Hard archive (stoat#96): delete an archived plan and everything that is only about it, after
/// writing its YAML out. Archiving keeps a plan's history, which is the right default and means the
/// store only ever grows; purging is for a plan that should not be kept at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>People only.</b> REST and the plans page, and no MCP tool, for the same reason there is none
/// for approving a node: an agent able to delete plans is no safeguard. And only an ARCHIVED plan:
/// archiving is the step that can be undone, so a purge is always the second of two decisions, and
/// no agent working the plan loses its claim mid-node.
/// </para>
/// <para>
/// What goes: the plan's stream (and with it every approval), each claim stream with its steps, each
/// publish baseline, and their documents. What stays: run evidence, which is shared across plans and
/// has its own retention (stoat#95), and memories filed under the plan, which archive rather than
/// delete by design. Refused while an active plan still depends on one of its nodes.
/// </para>
/// <para>
/// Streams first, then documents. A purge that stops between the two leaves the plan's document in
/// place, so running it again finds the plan and finishes; the other order would leave streams that a
/// projection rebuild could turn back into a plan nobody can see to purge.
/// </para>
/// </remarks>
public sealed class PlanPurger
{
    public const string PurgedPathKey = "Stoat:PurgedPath";

    private readonly IDocumentSessionFactory _store;
    private readonly IStreamPurger _streams;
    private readonly IPlanReader _plans;
    private readonly string _purgedPath;

    public PlanPurger(IDocumentSessionFactory store, IStreamPurger streams, IPlanReader plans, IConfiguration configuration)
    {
        _store = store;
        _streams = streams;
        _plans = plans;
        _purgedPath = configuration[PurgedPathKey]
                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".stoat", "purged");
    }

    /// <param name="confirm">Must be the slug, typed again. The page asks a person for it; the API asks a caller.</param>
    public async Task<PlanPurgeResult> PurgeAsync(string slug, string? confirm, string by, DateTimeOffset now, CancellationToken ct)
    {
        PlanRecord? plan;
        List<string> claims;
        List<string> baselines;
        await using (var query = _store.QuerySession())
        {
            plan = await query.LoadAsync<PlanRecord>(PlanRecord.KeyFor(slug), ct);
            if (plan is null) return new PlanPurgeResult(slug, [], NotFound: true);

            // By the claims' own Plan field, not the plan's current nodes: a node removed after it
            // was claimed left its claim stream behind.
            claims = (await query.Query<NodeClaim>().Where(x => x.Plan == slug).ToListAsync(ct)).Select(x => x.Id).ToList();
            baselines = (await query.Query<PublishBaseline>().Where(x => x.Plan == slug).ToListAsync(ct)).Select(x => x.Id).ToList();
        }

        if (confirm != slug)
        {
            return new PlanPurgeResult(slug, [$"type the plan's slug, '{slug}', to confirm: a purge cannot be undone"]);
        }

        if (!plan.Archived)
        {
            return new PlanPurgeResult(slug, [$"'{slug}' is active. Archive it first: only an archived plan can be purged"]);
        }

        var dependents = dependentsOn(slug, await _plans.LoadAsync(ct));
        if (dependents.Count > 0)
        {
            return new PlanPurgeResult(slug, dependents
                .Select(x => $"{x.Node} in active plan '{x.Plan}' depends on {x.Dependency}")
                .ToList());
        }

        var yaml = PlanParser.Export(plan.ToDocument());
        Directory.CreateDirectory(_purgedPath);
        var exportPath = Path.Combine(_purgedPath, $"{slug}-{now:yyyyMMdd-HHmmss}.yaml");
        await File.WriteAllTextAsync(exportPath, yaml, ct);

        var streams = new List<string> { PlanRecord.KeyFor(slug) };
        streams.AddRange(claims);
        streams.AddRange(baselines);
        await _streams.PurgeAsync(streams, ct);

        await using (var session = _store.LightweightSession())
        {
            session.Delete<PlanRecord>(PlanRecord.KeyFor(slug));
            foreach (var id in claims) session.Delete<NodeClaim>(id);
            foreach (var id in baselines) session.Delete<PublishBaseline>(id);
            session.Store(new PurgedPlan { Id = slug, Title = plan.Title, By = by, PurgedAt = now, ExportPath = exportPath });
            await session.SaveChangesAsync(ct);
        }

        return new PlanPurgeResult(slug, [], exportPath, yaml, streams.Count);
    }

    private static List<(string Plan, string Node, string Dependency)> dependentsOn(string slug, PlanRegistry active)
        => active.All()
            .Where(x => x.Slug != slug && x.Document is not null)
            .SelectMany(x => x.Document!.Nodes.SelectMany(node => node.DependsOn
                .Where(d => PlanRefs.IsQualified(d) && PlanRefs.Split(d).Plan == slug)
                .Select(d => (x.Slug, node.Id, d))))
            .ToList();
}
