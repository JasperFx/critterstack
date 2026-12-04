namespace CritterStack.Coordination.Plans;

/// <summary>
/// Loads the active plans as a <see cref="PlanRegistry"/> snapshot — the same per-request
/// shape as <see cref="Observations.IObservationReader"/>: the store is the record, the
/// registry is a view of it, and everything downstream (status derivation, pollers, tools)
/// stays synchronous over the snapshot.
/// </summary>
public interface IPlanReader
{
    Task<PlanRegistry> LoadAsync(CancellationToken ct);
}

/// <summary>The production reader, over the <see cref="PlanRecord"/> snapshots. Archived plans
/// are not active and do not load; their streams remain.</summary>
public sealed class CritterStackPlanReader : IPlanReader
{
    private readonly IDocumentSessionFactory _store;

    public CritterStackPlanReader(IDocumentSessionFactory store)
    {
        _store = store;
    }

    public async Task<PlanRegistry> LoadAsync(CancellationToken ct)
    {
        await using var session = _store.QuerySession();
        var records = await session.Query<PlanRecord>().ToListAsync(ct);

        return new PlanRegistry(records.Where(x => !x.Archived).Select(x => x.ToRegisteredPlan()));
    }
}

/// <summary>Hands back a fixed registry — the test double.</summary>
public sealed class FixedPlanReader : IPlanReader
{
    private readonly PlanRegistry _plans;

    public FixedPlanReader(PlanRegistry plans)
    {
        _plans = plans;
    }

    public Task<PlanRegistry> LoadAsync(CancellationToken ct) => Task.FromResult(_plans);
}
