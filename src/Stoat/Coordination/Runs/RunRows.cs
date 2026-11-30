using System.Collections.Concurrent;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;

namespace Stoat.Coordination.Runs;

/// <summary>
/// The facts of a run that Bobcat.Ui's run projection does not keep, and critterstack's layers need: the method a theory
/// row belongs to (<c>ParentSpecId</c>), an Acceptance spec's <c>Lifecycle</c>, and the publisher's own
/// <c>AcceptanceFailing</c> and <c>DroppedEvents</c> counts on <c>run_finished</c>. The wire records carry all four
/// (<see cref="ScenarioStarted"/>, <see cref="ScenarioFinished"/>, <see cref="RunFinished"/>); Bobcat.Ui 1.2.3's
/// <c>RunProjection</c> / <c>ScenarioProjection</c> never store them.
/// </summary>
/// <remarks>
/// <para>
/// A row folds into its method's identity everywhere critterstack joins on one: slice evidence, <c>slice_coverage</c>,
/// <c>failing_spec</c>, gate failures (<see cref="SpecOutcomes.Group"/>). Without the parent, every row is a spec of its
/// own and a slice bound to the method sees none of them.
/// </para>
/// <para>
/// Fed from the same events the console folds, read with Bobcat.Ui's public wire types: <see cref="RunRowsIngestTap"/>
/// sees each <c>POST /api/ingest</c> batch before Bobcat.Ui's endpoint does, and <see cref="RunRowsReplay"/> reads every
/// run's archive (<c>MonitorRunRegistry.ReadArchive</c>) at start. ⚠️ A stopgap: delete it once Bobcat.Ui's projections
/// carry the four fields.
/// </para>
/// </remarks>
public sealed class RunRows
{
    private sealed class Entry
    {
        public readonly ConcurrentDictionary<string, string> Parents = new(StringComparer.Ordinal);
        public readonly ConcurrentDictionary<string, string> Lifecycles = new(StringComparer.Ordinal);
        public int? AcceptanceFailing;
        public int? DroppedEvents;
    }

    private readonly ConcurrentDictionary<Guid, Entry> _runs = new();

    /// <summary>Take what these events say. Anything but the four facts is ignored; an event repeated changes nothing.</summary>
    public void Observe(IEnumerable<MonitorEvent?> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case ScenarioStarted { ParentSpecId: { Length: > 0 } parent } started:
                    entryFor(started.RunId).Parents[started.Uid] = parent;
                    break;
                case ScenarioFinished finished:
                    var entry = entryFor(finished.RunId);
                    if (finished.ParentSpecId is { Length: > 0 } parentOf) entry.Parents[finished.Uid] = parentOf;
                    if (finished.Lifecycle is { Length: > 0 } lifecycle) entry.Lifecycles[finished.Uid] = lifecycle;
                    break;
                case RunFinished done:
                    var run = entryFor(done.RunId);
                    run.AcceptanceFailing = done.AcceptanceFailing;
                    run.DroppedEvents = done.DroppedEvents;
                    break;
            }
        }
    }

    /// <summary>The method a row of this run belongs to, or null for a scenario that is not a row.</summary>
    public string? ParentOf(Guid runId, string uid)
        => _runs.TryGetValue(runId, out var entry) && entry.Parents.TryGetValue(uid, out var parent) ? parent : null;

    /// <summary>"Acceptance" for an Acceptance spec, null for a Regression one.</summary>
    public string? LifecycleOf(Guid runId, string uid)
        => _runs.TryGetValue(runId, out var entry) && entry.Lifecycles.TryGetValue(uid, out var lifecycle) ? lifecycle : null;

    /// <summary>The publisher's own count of Acceptance specs not yet passing, from <c>run_finished</c>.</summary>
    public int? AcceptanceFailingOf(Guid runId) => _runs.TryGetValue(runId, out var entry) ? entry.AcceptanceFailing : null;

    /// <summary>
    /// Acceptance specs not yet passing: the publisher's own count when its <c>run_finished</c> carried one, else the
    /// scenarios the console saw (a supervisor's <c>run_finished</c> carries no count, while its workers' scenarios do).
    /// Null when neither says anything, so an older run does not read as "0 acceptance failing".
    /// </summary>
    public int? AcceptanceFailingCount(RunProjection run)
        => AcceptanceFailingOf(run.RunId)
           ?? (run.Scenarios.Count(s => SpecOutcomes.IsAcceptanceFailing(s.Outcome)) is var seen and > 0 ? seen : null);

    /// <summary>How many events the publisher said it dropped, from <c>run_finished</c>.</summary>
    public int? DroppedEventsOf(Guid runId) => _runs.TryGetValue(runId, out var entry) ? entry.DroppedEvents : null;

    /// <summary>A run the console no longer holds.</summary>
    public void Forget(Guid runId) => _runs.TryRemove(runId, out _);

    private Entry entryFor(Guid runId) => _runs.GetOrAdd(runId, _ => new Entry());
}
