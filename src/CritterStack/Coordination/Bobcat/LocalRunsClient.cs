using Bobcat.Ui.Runs;
using CritterStack.Coordination.Runs;

namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// Reads runs straight out of the console's registry, in the same process.
/// </summary>
/// <remarks>
/// <para>
/// This is what retired the poll. Before the fold the console was a separate MIT application and
/// the only honest way to read it was its documented HTTP surface — critterstack held no reference to
/// Bobcat, so <see cref="BobcatRunsClient"/> spoke the wire shape and nothing else. After the
/// fold that same call became critterstack asking <c>http://localhost:5525/api/runs</c> of itself:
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
/// <see cref="BobcatRunsClient"/> is still registered when <c>CritterStack:BobcatUrl</c> names a remote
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
    /// The whole board in ONE acquisition of the registry's gate, reading each run's <see cref="RunProjection.Outcomes"/>
    /// (critterstack#21, #60).
    /// </summary>
    /// <remarks>
    /// The sweep used to take the gate once for the summaries and once more per run for its scenarios. Inside the gate this
    /// only COPIES: the summary and the finished specifications' verdicts. Folding them into verdicts, sorting and recording
    /// all happen outside it, in <see cref="BobcatPoller"/>. A scenario still running is progress, never evidence, so it is
    /// not copied. <c>Outcomes</c> is what a settled run keeps (bobcat#886), so a run reads the same before and after it
    /// settles; it holds a row only for a specification its worker published, never a forwarded plain test, which spec
    /// evidence leaves out anyway (#18).
    /// </remarks>
    public Task<IReadOnlyList<BobcatBoardRun>> FetchBoardAsync(CancellationToken ct)
        => Task.FromResult(_registry.ReadAll<IReadOnlyList<BobcatBoardRun>>(all =>
        {
            var board = new List<BobcatBoardRun>(all.Count);
            foreach (var r in all) board.Add(copy(r));
            return board;
        }));

    /// <summary>
    /// The board's run ids and a copy of just the runs <paramref name="read"/> asks for, in ONE acquisition of the registry's
    /// gate (critterstack#21, fix 2): an incremental sweep's read. Taking the ids and the copies together means the two can
    /// never disagree about which runs are on the board. Naming a run costs nothing; only the runs asked for have their
    /// <see cref="RunProjection.Outcomes"/> copied, so the time inside the gate follows what changed, not the board.
    /// </summary>
    /// <remarks>
    /// Bobcat.Ui's <c>ReadRuns</c> (bobcat#887) reads named runs alone, but the sweep also needs every id on the board, to drop
    /// a run ejected by hand or by the archive's age sweep, which raise no event; one <c>ReadAll</c> gives both.
    /// </remarks>
    public Task<BobcatBoardDelta> FetchBoardDeltaAsync(Func<Guid, bool> read, CancellationToken ct)
        => Task.FromResult(_registry.ReadAll(all =>
        {
            var board = new List<Guid>(all.Count);
            var copied = new List<BobcatBoardRun>();
            foreach (var r in all)
            {
                board.Add(r.RunId);
                if (read(r.RunId)) copied.Add(copy(r));
            }

            return new BobcatBoardDelta(board, copied);
        }));

    // Inside the gate: the summary and the finished specifications' verdicts, nothing folded.
    private static BobcatBoardRun copy(RunProjection r)
        => new(ToRun(r), finishedOf(r.Outcomes));

    private static List<BobcatScenario> finishedOf(RunOutcomes outcomes)
    {
        var finished = new List<BobcatScenario>(outcomes.Specifications.Count);
        foreach (var s in outcomes.Specifications)
        {
            if (s.Outcome is null) continue;
            finished.Add(new BobcatScenario(s.Uid, s.Outcome, s.FinishedAt, s.ParentSpecId, s.Feature));
        }

        return finished;
    }

    /// <summary>The console's run as critterstack observes it, from what a settled run keeps too (critterstack#60).</summary>
    public static BobcatRun ToRun(RunProjection r)
        => toRun(r, r.Outcomes.Counts.Finished, SpecOutcomes.AcceptanceFailingCount(r));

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
        => Task.FromResult(_registry.Read<IReadOnlyList<BobcatScenario>>(runId, run => run.Outcomes.Specifications
            .Select(s => new BobcatScenario(s.Uid, s.Outcome, s.FinishedAt, s.ParentSpecId, s.Feature))
            .ToList()) ?? []);
}
