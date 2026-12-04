using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using CritterStack.Coordination.Runs;
using CritterStack.Coordination.Gates;

namespace CritterStack.Tests;

/// <summary>
/// What a gate reads off the run console's in-flight run. The supervisor's run_progress is
/// the authority when it speaks (bobcat#767 gives it the verdict split); an in-process run with no
/// supervisor is counted off the scenarios the console has folded, so its bar colours too.
/// </summary>
public class LiveRunProgressTests
{
    private static readonly Guid runId = Guid.Parse("9a1f1a1e-0000-0000-0000-000000000157");

    private static DateTimeOffset at(string iso) => DateTimeOffset.Parse(iso);

    private static RunProjection fold(params MonitorEvent[] events)
    {
        var projection = new RunProjection(runId);
        foreach (var @event in events) projection.Apply(@event);
        return projection;
    }

    private static RunStarted started(int total) => new(runId, "CoreTests", "/repo", "main", "supervised", at("2026-10-22T10:00:00Z"), total);

    [Fact]
    public void the_supervisors_heartbeat_is_the_count_and_the_split_when_it_sends_one()
    {
        var run = fold(
            started(275),
            new RunProgress(runId, 252_000, 143, 275, 4, "Orders/a", "Orders / a", 94_000, null, at("2026-10-22T10:04:12Z"),
                Passed: 140, Failed: 3, Retried: 2, WorkersBusy: 4));

        LiveRunProgress.From(run).ShouldBe(new LiveRunProgress(runId, 143, 275, 4, 0, "Orders / a",
            Passed: 140, Failed: 3, Retried: 2, WorkersBusy: 4, ElapsedMs: 252_000));
    }

    [Fact]
    public void an_older_supervisors_heartbeat_leaves_the_split_unsaid_rather_than_guessed()
    {
        // A heartbeat without the split is the authority on the count; the scenarios it did not count are
        // not folded in behind its back, so the bar shows a count and no colours.
        var run = fold(
            started(275),
            new ScenarioStarted(runId, "Orders/a", "Orders", "a", 1, at("2026-10-22T10:00:01Z")),
            new ScenarioFinished(runId, "Orders/a", "CleanPass", 1, 10, null),
            new RunProgress(runId, 2000, 20, 275, 4, null, null, null, null, at("2026-10-22T10:00:02Z")));

        var live = LiveRunProgress.From(run);
        live.Done.ShouldBe(20);
        live.Passed.ShouldBeNull();
        live.Failed.ShouldBeNull();
        live.Retried.ShouldBeNull();
        live.WorkersBusy.ShouldBeNull();
    }

    [Fact]
    public void a_total_the_run_has_already_passed_is_never_read_as_its_size()
    {
        // bobcat#893: a declared total smaller than what already finished was the wrong one (a filter it did not say)
        var run = fold(
            started(1),
            new ScenarioStarted(runId, "Orders/a", "Orders", "a", 1, at("2026-10-22T10:00:01Z")),
            new ScenarioFinished(runId, "Orders/a", "CleanPass", 1, 10, null),
            new ScenarioStarted(runId, "Orders/b", "Orders", "b", 1, at("2026-10-22T10:00:01Z")),
            new ScenarioFinished(runId, "Orders/b", "CleanPass", 1, 10, null));

        var live = LiveRunProgress.From(run);
        live.Done.ShouldBe(2);
        live.Total.ShouldBeNull();
    }

    [Fact]
    public void an_in_process_run_with_no_supervisor_is_counted_off_its_scenarios()
    {
        var run = fold(
            started(4),
            new ScenarioStarted(runId, "Orders/a", "Orders", "a", 1, at("2026-10-22T10:00:01Z")),
            new ScenarioFinished(runId, "Orders/a", "CleanPass", 1, 10, null),
            new ScenarioStarted(runId, "Orders/b", "Orders", "b", 1, at("2026-10-22T10:00:01Z")),
            new ScenarioFinished(runId, "Orders/b", "Failed", 1, 10, "boom"),
            new ScenarioStarted(runId, "Orders/c", "Orders", "c", 2, at("2026-10-22T10:00:02Z")),
            new ScenarioFinished(runId, "Orders/c", "PassOnRetry", 2, 10, null),
            new ScenarioStarted(runId, "Orders/d", "Orders", "d", 1, at("2026-10-22T10:00:03Z")));

        var live = LiveRunProgress.From(run);
        live.Done.ShouldBe(3);
        live.Total.ShouldBe(4);
        live.Passed.ShouldBe(2);
        live.Failed.ShouldBe(1);
        live.Retried.ShouldBe(1);
        live.WorkersBusy.ShouldBeNull();
        live.ElapsedMs.ShouldBeNull();
    }
}
