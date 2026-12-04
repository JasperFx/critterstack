using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// The Bobcat observation events carry what changed, not the whole window, and the
/// one property that makes that safe is that folding the changes gives back exactly what
/// folding the whole window did. Every test here is that property from one direction.
/// </summary>
public class ObservationDeltaTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private static BobcatRun run(Guid id, int minutesAgo, bool finished = true, int progress = 0, string? tag = null)
        => new(id, "Suite", finished, false, finished ? 0 : null, Noon.AddMinutes(-minutesAgo), tag, 10,
            finished ? 10 : progress, finished ? 10 : progress, finished ? 0 : null, 0, 0);

    private static BobcatObservation window(params BobcatRun[] runs) => new(runs, null, Noon);

    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    [Fact]
    public void a_run_finishing_carries_that_run_and_nothing_else()
    {
        var earlier = window(run(A, 30), run(B, 20), run(C, 5, finished: false, progress: 3));
        var newer = window(run(A, 30), run(B, 20), run(C, 5));

        var changes = newer.ChangesFrom(earlier);

        changes.Changed.Select(x => x.RunId).ShouldBe([C]);
        changes.Removed.ShouldBeEmpty();
    }

    [Fact]
    public void a_run_scrolling_off_the_window_is_removed_by_id()
    {
        var earlier = window(run(A, 30), run(B, 20));
        var newer = window(run(B, 20));

        var changes = newer.ChangesFrom(earlier);

        changes.Changed.ShouldBeEmpty();
        changes.Removed.ShouldBe([A]);
    }

    [Fact]
    public void folding_the_changes_gives_back_the_settled_window_in_any_wire_order()
    {
        var earlier = window(run(A, 30), run(B, 20, finished: false, progress: 4));
        // The wire's order is not ours to rely on; SameAs must still see the fold as the same window.
        var newer = window(run(C, 1, finished: false, progress: 1), run(B, 20), run(A, 30));

        var folded = earlier.Settled().Applying(newer.ChangesFrom(earlier));

        folded.Runs.ShouldBe(newer.Settled().Runs);
        folded.SameAs(newer).ShouldBeTrue();
    }

    [Fact]
    public void an_unreachable_viewer_removes_every_run_and_carries_the_error()
    {
        var earlier = window(run(A, 30), run(B, 20));
        var failed = new BobcatObservation([], "Connection refused", Noon);

        var folded = earlier.Applying(failed.ChangesFrom(earlier));

        folded.Runs.ShouldBeEmpty();
        folded.Error.ShouldBe("Connection refused");
    }

    [Fact]
    public void a_snapshot_folded_from_a_pre_94_event_still_folds_changes()
    {
        var state = new BobcatRunsState();
        state.Apply(new BobcatRunsObserved(window(run(A, 30), run(B, 5, finished: false, progress: 2))));

        var newer = window(run(A, 30), run(B, 5));
        state.Apply(newer.ChangesFrom(state.Latest));

        state.Latest.Runs.ShouldBe(newer.Settled().Runs);
    }

    // ------------------------------------------------------------------- spec evidence

    private static SpecVerdict verdict(string identity, string outcome, Guid runId, int minutesAgo, string? tag = null)
        => new(identity, outcome, runId, Noon.AddMinutes(-minutesAgo), tag);

    private static SpecEvidenceObservation evidence(params SpecVerdict[] verdicts) => new(verdicts, null, Noon);

    [Fact]
    public void verdicts_already_held_are_not_carried_again()
    {
        var earlier = SpecEvidenceObservation.None.MergedWith(evidence(
            verdict("F/one", "CleanPass", A, 30), verdict("F/two", "CleanPass", A, 30)));

        // The same run is still on the window, and a new one has failed F/three.
        var window = evidence(
            verdict("F/one", "CleanPass", A, 30), verdict("F/two", "CleanPass", A, 30), verdict("F/three", "Failed", B, 1));

        earlier.MergedWith(window).VerdictsChangedFrom(earlier).Select(x => x.Identity).ShouldBe(["F/three"]);
    }

    [Fact]
    public void folding_the_changed_verdicts_gives_back_the_merge_of_the_whole_window()
    {
        var earlier = SpecEvidenceObservation.None.MergedWith(evidence(
            verdict("F/one", "CleanPass", A, 30),
            verdict("F/two", "Failed", A, 30),
            verdict("F/two", "CleanPass", A, 30, tag: "plan/node")));

        // A newer run re-proves one, flips another, adds a third; an OLDER verdict for F/one must
        // lose the merge and so must not be carried.
        var window = evidence(
            verdict("F/one", "CleanPass", B, 2),
            verdict("F/one", "Failed", C, 60),
            verdict("F/two", "CleanPass", B, 2),
            verdict("F/three", "PassOnRetry", B, 2));

        var merged = earlier.MergedWith(window);
        var state = new SpecEvidenceState();
        state.Apply(new SpecEvidenceChanged(earlier.Verdicts, null, Noon.AddMinutes(-30)));
        state.Apply(new SpecEvidenceChanged(merged.VerdictsChangedFrom(earlier), null, Noon));

        state.Latest.Verdicts.ShouldBe(merged.Verdicts);
    }

    [Fact]
    public void a_snapshot_folded_from_a_pre_94_event_still_folds_changed_verdicts()
    {
        var state = new SpecEvidenceState();
        state.Apply(new SpecEvidenceObserved(evidence(verdict("F/one", "CleanPass", A, 30))));
        state.Apply(new SpecEvidenceChanged([verdict("F/two", "Failed", B, 1)], null, Noon));

        state.Latest.Verdicts.Select(x => x.Identity).ShouldBe(["F/one", "F/two"]);
    }
}
