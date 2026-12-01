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

    /// <summary>
    /// The whole board in ONE acquisition of the registry's gate, reading each run's
    /// <see cref="RunProjection.Scenarios"/> once (critterstack#21).
    /// </summary>
    /// <remarks>
    /// The sweep used to take the gate once for the summaries and once more per run for its scenarios, and to read
    /// <c>Scenarios</c> two or three times per run per sweep (the finished count, the acceptance count, the detail): each read
    /// rebuilds Bobcat.Ui's forwarded-test mirror (JasperFx/bobcat#885), and ingestion waits on the gate meanwhile. Inside
    /// the gate this only COPIES: the summary and the finished scenarios' six fields. Folding them into verdicts, sorting and
    /// recording all happen outside it, in <see cref="BobcatPoller"/>. A scenario still running is progress, never evidence,
    /// so it is not copied.
    /// </remarks>
    public Task<IReadOnlyList<BobcatBoardRun>> FetchBoardAsync(CancellationToken ct)
        => Task.FromResult(_registry.ReadAll<IReadOnlyList<BobcatBoardRun>>(all =>
        {
            var board = new List<BobcatBoardRun>(all.Count);
            foreach (var r in all)
            {
                var scenarios = r.Scenarios;
                var finished = new List<BobcatScenario>(scenarios.Count);
                foreach (var s in scenarios)
                {
                    if (s.Outcome is null) continue;
                    finished.Add(new BobcatScenario(s.Uid, s.Outcome, s.FinishedAt, s.ParentSpecId, s.Feature, s.State));
                }

                board.Add(new BobcatBoardRun(toRun(r, finished.Count, SpecOutcomes.AcceptanceFailingCount(r, scenarios)), finished));
            }

            return board;
        }));

    /// <summary>The console's run as critterstack observes it.</summary>
    public static BobcatRun ToRun(RunProjection r)
    {
        var scenarios = r.Scenarios;
        return toRun(r, scenarios.Count(s => s.Outcome != null), SpecOutcomes.AcceptanceFailingCount(r, scenarios));
    }

    private static BobcatRun toRun(RunProjection r, int scenariosFinished, int? acceptanceFailing)
        => new(
            r.RunId,
            r.Suite,
            r.Finished,
            r.Orphaned,
            r.ExitCode,
            r.StartedAt,
            r.Tag,
            r.TotalScenarios,
            scenariosFinished,
            r.Passed,
            r.Failed,
            r.PassedOnRetry,
            r.Indeterminate,
            acceptanceFailing,
            r.Session);

    public Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
        => Task.FromResult(_registry.Read<IReadOnlyList<BobcatScenario>>(runId, run => run.Scenarios
            .Select(s => new BobcatScenario(s.Uid, s.Outcome, s.FinishedAt, s.ParentSpecId, s.Feature, s.State))
            .ToList()) ?? []);

    /// <summary>
    /// The runs that are over (finished or orphaned), read cheaply under the gate: no scenarios, so no mirror. What
    /// <see cref="RunObservationService"/> compares against the last sweep to tell a batch that settled a run, whose verdict
    /// someone is waiting on, from one that only moved progress.
    /// </summary>
    /// <remarks>Keyed with <see cref="RunProjection.Finished"/>, so an orphaned run that comes back and finishes is news too.</remarks>
    public static IReadOnlySet<(Guid RunId, bool Finished)> SettledRuns(MonitorRunRegistry registry)
        => registry.ReadAll<IReadOnlySet<(Guid RunId, bool Finished)>>(all =>
        {
            var settled = new HashSet<(Guid RunId, bool Finished)>();
            foreach (var r in all)
            {
                if (r.Finished || r.Orphaned) settled.Add((r.RunId, r.Finished));
            }

            return settled;
        });
}
