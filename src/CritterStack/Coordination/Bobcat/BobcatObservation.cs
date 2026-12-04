using System.Text.RegularExpressions;
using CritterStack.Coordination.Observations;

namespace CritterStack.Coordination.Bobcat;

/// <summary>
/// One Bobcat run as critterstack observes it over HTTP — the mirror of Bobcat's <c>RunSummary</c> on
/// <c>GET /api/runs</c>. Deliberately a mirror record and not a shared assembly: Bobcat is MIT
/// and critterstack is BSL, and the wire shape is the contract between them, exactly as it already is
/// between Bobcat's test publisher and Bobcat's own viewer. <c>AcceptanceFailing</c> (bobcat#545)
/// is the run's count of Acceptance specs not yet passing: never a failure and never why a
/// run exits non-zero, so a gate reads the exit code as before and only names the count. <c>Session</c> is the agent session that
/// started the run (Bobcat stamps <c>CLAUDE_CODE_SESSION_ID</c> on <c>run_started</c>, bobcat#389): an observed fact that never
/// changes, and what ties a run to its session's page (critterstack#17). Null from a run nobody's session started, and in events
/// recorded before it was kept.
/// </summary>
public record BobcatRun(
    Guid RunId,
    string Suite,
    bool Finished,
    bool Orphaned,
    int? ExitCode,
    DateTimeOffset? StartedAt,
    string? Tag,
    int? TotalScenarios,
    int ScenariosFinished,
    int? Passed,
    int? Failed,
    int? PassedOnRetry,
    int? Indeterminate,
    int? AcceptanceFailing = null,
    string? Session = null)
{
    /// <summary>
    /// The run as a fact critterstack records: unchanged once it has finished or been orphaned, and with
    /// its progress counts dropped while it is still in flight.
    /// </summary>
    /// <remarks>
    /// Progress is not a state change. While it counted as one, every batch a running suite
    /// ingested was news, and each appended the whole run window: 98,035 events and 8 GB on one
    /// box. Dropping the counts rather than only ignoring them in <see cref="BobcatObservation.SameAs"/>
    /// keeps the snapshot honest too, since a count stored at the last real change would read as
    /// current long after it stopped being so. Live progress belongs in memory.
    /// </remarks>
    public BobcatRun Settled()
        => Finished || Orphaned
            ? this
            : this with { ScenariosFinished = 0, Passed = null, Failed = null, PassedOnRetry = null, Indeterminate = null, AcceptanceFailing = null };
}

/// <summary>One run under a step's tag: <paramref name="Unit"/> is what follows the step's tag, a Bobcat
/// <c>Gate</c>'s <c>{project}.{framework}</c>, or null for a run tagged with the step's own tag.</summary>
public partial record UnitRun(string? Unit, BobcatRun Run)
{
    /// <summary>Whether this is one unit of a Bobcat <c>Gate</c>, <c>{project}.{framework}</c>. Under a gate with no steps that
    /// shape is what tells a unit from a run tagged for a step, which must never prove that gate.</summary>
    public bool IsGateUnit => Unit is not null && GateUnitRegex().IsMatch(Unit);

    [GeneratedRegex(@"^[^/]+\.net[a-z]*\d[\d.]*$")]
    private static partial Regex GateUnitRegex();
}

/// <summary>
/// What the Bobcat viewer last told us, or why we couldn't ask. Same observed-never-asserted
/// stance as <see cref="GitHub.GitHubObservation"/> and <see cref="NuGet.NuGetObservation"/>:
/// a test-run-gate renders from evidence critterstack went and fetched, never from an agent's claim
/// that a suite passed.
/// </summary>
public record BobcatObservation(
    IReadOnlyList<BobcatRun> Runs,
    string? Error,
    DateTimeOffset ObservedAt)
{
    /// <summary>Same runs in the same states and the same (absence of) error — timestamp ignored,
    /// and so is a running suite's progress (<see cref="BobcatRun.Settled"/>).</summary>
    public bool SameAs(BobcatObservation other)
        => Error == other.Error && Settled().Runs.SequenceEqual(other.Settled().Runs);

    /// <summary>Nothing observed yet — what a fold starts from.</summary>
    public static readonly BobcatObservation None = new([], null, DateTimeOffset.MinValue);

    /// <summary>
    /// This observation with every run <see cref="BobcatRun.Settled"/>, in one canonical order
    /// (start, then id). The order matters only to <see cref="SameAs"/>: a window rebuilt from
    /// changes must compare equal to the same window read off the wire.
    /// </summary>
    public BobcatObservation Settled() => this with { Runs = canonical(Runs.Select(x => x.Settled())) };

    /// <summary>How this (newer) observation moved from <paramref name="earlier"/>: the settled runs
    /// that are new or different, and the ids of the runs that are gone.</summary>
    public BobcatRunsChanged ChangesFrom(BobcatObservation earlier)
    {
        var before = byId(earlier.Settled().Runs);
        var after = byId(Settled().Runs);

        var changed = after.Values
            .Where(x => !before.TryGetValue(x.RunId, out var known) || known != x)
            .ToList();
        var removed = before.Keys.Where(x => !after.ContainsKey(x)).ToList();

        return new BobcatRunsChanged(canonical(changed), removed, Error, ObservedAt);
    }

    /// <summary>This observation with <paramref name="e"/> folded in — the inverse of
    /// <see cref="ChangesFrom"/>, so <c>earlier.Applying(newer.ChangesFrom(earlier))</c> is
    /// <c>newer.Settled()</c>.</summary>
    public BobcatObservation Applying(BobcatRunsChanged e)
    {
        // Settled first: a snapshot folded from a pre-#94 event still holds in-flight counts.
        var runs = byId(Runs.Select(x => x.Settled()));
        foreach (var id in e.Removed) runs.Remove(id);
        foreach (var run in e.Changed) runs[run.RunId] = run;

        return new BobcatObservation(canonical(runs.Values), e.Error, e.ObservedAt);
    }

    // Last one wins on a repeated id, which the wire never sends; a dictionary that threw on it
    // would turn a viewer quirk into a failed sweep.
    private static Dictionary<Guid, BobcatRun> byId(IEnumerable<BobcatRun> runs)
    {
        var index = new Dictionary<Guid, BobcatRun>();
        foreach (var run in runs) index[run.RunId] = run;
        return index;
    }

    private static List<BobcatRun> canonical(IEnumerable<BobcatRun> runs)
        => runs.OrderBy(x => x.StartedAt ?? DateTimeOffset.MinValue).ThenBy(x => x.RunId).ToList();
}

/// <summary>
/// Snapshot of every run the Bobcat viewer knows about, indexed by correlation tag — the
/// read-time view of the <c>BobcatRunsState</c> document. One sweep fetches the whole list
/// rather than one call per gate — the viewer is a localhost process
/// holding tens of runs, so per-tag queries would be more round trips for no benefit.
///
/// <para>
/// <c>Error</c> is kept and surfaced rather than swallowed. A gate whose evidence source is
/// unreachable must render "unknown", never "waiting" — the difference between "no run yet"
/// and "we cannot see whether there was a run" is exactly the kind of thing the derivation-
/// first rule exists to protect.
/// </para>
/// </summary>
public sealed class BobcatStatusCache
{
    private readonly Lock _gate = new();
    private BobcatObservation _latest = new([], null, DateTimeOffset.MinValue);

    public bool Upsert(BobcatObservation observation)
    {
        lock (_gate)
        {
            var changed = !_latest.SameAs(observation);
            _latest = observation;
            return changed;
        }
    }

    /// <summary>Whether a sweep has ever completed. Before the first one, gates are unknown
    /// rather than waiting — we have not looked yet.</summary>
    public bool Observed
    {
        get { lock (_gate) return _latest.ObservedAt != DateTimeOffset.MinValue; }
    }

    public string? Error
    {
        get { lock (_gate) return _latest.Error; }
    }

    /// <summary>
    /// The most recent run carrying this tag, or null. Latest wins because gates re-run and
    /// the plan cares about the current state of the evidence, not its history — the history
    /// stays on Bobcat's run cards, which is where the drill-in link points.
    /// </summary>
    public BobcatRun? LatestFor(string tag)
    {
        lock (_gate)
        {
            return _latest.Runs
                .Where(x => x.Tag == tag)
                .OrderByDescending(x => x.StartedAt ?? DateTimeOffset.MinValue)
                .FirstOrDefault();
        }
    }

    /// <summary>Every run the console holds right now, newest first: the window a node's run list reads (critterstack#16).</summary>
    public IReadOnlyList<BobcatRun> All()
    {
        lock (_gate)
        {
            return _latest.Runs.OrderByDescending(x => x.StartedAt ?? DateTimeOffset.MinValue).ThenByDescending(x => x.RunId).ToList();
        }
    }

    /// <summary>
    /// The most recent run per tag at or under this one: the run tagged exactly <paramref name="tag"/>,
    /// as <see cref="LatestFor"/> finds it, with a null <see cref="UnitRun.Unit"/>, and the latest under each
    /// <c>{tag}/{unit}</c>. A Bobcat <c>Gate</c> (bobcat#772) publishes one run per unit under the process's
    /// <c>BOBCAT_RUN_TAG</c> as <c>{prefix}/{project}.{framework}</c>, so a step that runs one is N runs, none of
    /// them under the step's own tag.
    /// </summary>
    public IReadOnlyList<UnitRun> LatestUnder(string tag)
    {
        lock (_gate)
        {
            return _latest.Runs
                .Where(x => x.Tag is not null && (x.Tag == tag || x.Tag.StartsWith(tag + "/", StringComparison.Ordinal)))
                .GroupBy(x => x.Tag!, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(x => x.StartedAt ?? DateTimeOffset.MinValue).First())
                .Select(x => new UnitRun(x.Tag == tag ? null : x.Tag![(tag.Length + 1)..], x))
                .OrderBy(x => x.Unit ?? "", StringComparer.Ordinal)
                .ToList();
        }
    }
}
