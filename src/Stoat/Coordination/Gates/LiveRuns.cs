using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;

namespace Stoat.Coordination.Gates;

/// <summary>
/// How far a Bobcat run still in flight has got: read from the run console's memory when
/// the snapshot loads, and NEVER stored. The store records state changes only; this is the
/// count that change detection had to stop recording, back on the gate without growing anything.
/// </summary>
/// <param name="Done">Scenarios finished: the supervisor's heartbeat count when it sends one, else the
/// scenarios that have reported an outcome.</param>
/// <param name="Stalled">Tests the supervisor flagged as stalled that have not finished since.</param>
/// <param name="Longest">The longest-running test right now, when the supervisor says.</param>
/// <param name="Passed">The verdict split of <paramref name="Done"/> (bobcat#767): passed, failed
/// with no retry pending, and retried at least once. From the supervisor's run_progress when it carries
/// them, else counted off the scenarios the console has seen; null when neither says.</param>
/// <param name="WorkersBusy">Workers with a test in flight right now, when the supervisor says.</param>
/// <param name="ElapsedMs">How long the run has been going on the supervisor's clock, when it says.</param>
public record LiveRunProgress(Guid RunId, int Done, int? Total, int InFlight, int Stalled, string? Longest,
    int? Passed = null, int? Failed = null, int? Retried = null, int? WorkersBusy = null, long? ElapsedMs = null)
{
    /// <summary>The run console's in-flight run as the gate reads it: the supervisor's heartbeat first,
    /// the scenarios the console has folded second, so an in-process run with no supervisor still counts.</summary>
    /// <remarks>Counts come from <see cref="RunProjection.Outcomes"/> (critterstack#60). A stall is checked against the scenarios
    /// only while the run holds its detail, which a run in flight always does: a settled run has finished, and none is in flight.</remarks>
    public static LiveRunProgress From(RunProjection run)
    {
        var counts = run.Outcomes.Counts;
        var progress = run.Progress;
        var finished = run.HasDetail ? run.Scenarios.Where(s => s.Outcome is not null).Select(s => s.Uid).ToHashSet(StringComparer.Ordinal) : null;
        var done = progress?.Completed ?? counts.Finished;
        // A total the run has already passed was the wrong one (a whole project's count under a filter): unknown, as the run
        // console reads it since bobcat#893, never "16 of 6"
        var total = progress?.Total ?? run.TotalScenarios;

        return new LiveRunProgress(
            run.RunId,
            done,
            total is { } known && done > known ? null : total,
            progress?.InFlight ?? 0,
            finished is null ? 0 : run.Stalls.Count(stall => !finished.Contains(stall.Uid)),
            progress?.LongestRunningDisplayName,
            Passed: progress?.Passed ?? (progress is null ? counts.CleanPass + counts.PassOnRetry : null),
            Failed: progress?.Failed ?? (progress is null ? counts.Failed + counts.Aborted : null),
            Retried: progress?.Retried ?? (progress is null ? counts.Retried : null),
            WorkersBusy: progress?.WorkersBusy,
            ElapsedMs: progress?.ElapsedMs);
    }
}

/// <summary>The in-flight runs' live progress, by run id. Empty with no run console in this process.</summary>
public sealed class LiveRunCache
{
    private readonly Dictionary<Guid, LiveRunProgress> _byRun;

    public LiveRunCache(IEnumerable<LiveRunProgress>? runs = null) => _byRun = (runs ?? []).ToDictionary(x => x.RunId);

    public LiveRunProgress? For(Guid runId) => _byRun.GetValueOrDefault(runId);
}
