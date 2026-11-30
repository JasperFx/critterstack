using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;

namespace Stoat.Coordination.Bobcat;

/// <summary>
/// Reads runs straight out of the console's registry, in the same process.
/// </summary>
/// <remarks>
/// <para>
/// This is what retired the poll. Before the fold the console was a separate MIT application and
/// the only honest way to read it was its documented HTTP surface — Stoat held no reference to
/// Bobcat, so <see cref="BobcatRunsClient"/> spoke the wire shape and nothing else. After the
/// fold that same call became Stoat asking <c>http://localhost:5525/api/runs</c> of itself:
/// serialize a projection it already had in memory, push it through a loopback socket, and parse
/// it back into a near-identical record. Fifteen seconds apart, forever.
/// </para>
/// <para>
/// Reads go through <see cref="MonitorRunRegistry.ReadAll{T}"/> and
/// <see cref="MonitorRunRegistry.Read{T}"/> rather than <c>All()</c>, because a run mutates under
/// live ingestion and those take the registry's gate — the same discipline <c>RunEndpoints</c>
/// uses. The two calls still take the gate separately, exactly as the two HTTP requests were two
/// separate reads, so the interface's semantics are unchanged; the torn-read window just shrinks
/// from two round trips to two lock acquisitions.
/// </para>
/// <para>
/// <see cref="BobcatRunsClient"/> is still registered when <c>Stoat:BobcatUrl</c> names a remote
/// console (another machine's <c>bobcat ui</c> or critterstack): a host pointed at one has to go over the wire.
/// </para>
/// </remarks>
public sealed class LocalRunsClient : IBobcatRunsClient
{
    private readonly MonitorRunRegistry _registry;

    public LocalRunsClient(MonitorRunRegistry registry) => _registry = registry;

    public Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct)
        => Task.FromResult(_registry.ReadAll<IReadOnlyList<BobcatRun>>(all => all.Select(ToRun).ToList()));

    /// <summary>The console's run as critterstack observes it.</summary>
    public static BobcatRun ToRun(RunProjection r)
        => new(
            r.RunId,
            r.Suite,
            r.Finished,
            r.Orphaned,
            r.ExitCode,
            r.StartedAt,
            r.Tag,
            r.TotalScenarios,
            r.Scenarios.Count(s => s.Outcome != null),
            r.Passed,
            r.Failed,
            r.PassedOnRetry,
            r.Indeterminate,
            SpecOutcomes.AcceptanceFailingCount(r),
            r.Session);

    public Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
        => Task.FromResult(_registry.Read<IReadOnlyList<BobcatScenario>>(runId, run => run.Scenarios
            .Select(s => new BobcatScenario(s.Uid, s.Outcome, s.FinishedAt, s.ParentSpecId))
            .ToList()) ?? []);
}
