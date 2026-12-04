using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;

namespace CritterStack.Tests;

/// <summary>
/// The test-run-gate derivation, driven through the Bobcat OBSERVATION seam rather than an
/// in-process run registry — Bobcat is a separate MIT tool critterstack polls over HTTP, so what the
/// gate sees is a snapshot, and "we couldn't look" is a state the derivation has to have an
/// answer for.
/// </summary>
public class TestRunGateTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "critterstack-gate-tests", Guid.NewGuid().ToString("N"));

    private readonly BobcatStatusCache _runs = new();

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { }
    }

    private const string GatePlan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: build-it
            kind: issue
            repo: JasperFx/bobcat
            issue: 1
          - id: suite-green
            kind: test-run-gate
            depends_on: [build-it]
        """;

    private PlanStatusView status()
    {
        var result = PlanParser.Parse(GatePlan);
        result.Errors.ShouldBeEmpty();
        var plan = new RegisteredPlan("epic", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);

        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation(
            "JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, DateTimeOffset.UtcNow));

        return PlanStatus.For(plan, ObservationStores.Empty() with { GitHub = gitHub, Runs = _runs });
    }

    /// <summary>Record what one Bobcat sweep saw. Replaces the whole list, like a real sweep.</summary>
    private void observe(params BobcatRun[] runs)
        => _runs.Upsert(new BobcatObservation(runs, null, DateTimeOffset.UtcNow));

    private static BobcatRun running(Guid runId, string? tag, DateTimeOffset? at = null,
        int? total = 3, int finished = 0)
        => new(runId, "MySpecs", Finished: false, Orphaned: false, ExitCode: null,
            StartedAt: at ?? DateTimeOffset.UtcNow, Tag: tag, TotalScenarios: total,
            ScenariosFinished: finished, Passed: null, Failed: null,
            PassedOnRetry: null, Indeterminate: null);

    private static BobcatRun finished(Guid runId, string? tag, int exitCode, int passed, int failed,
        int passedOnRetry = 0, int indeterminate = 0, DateTimeOffset? at = null)
        => new(runId, "MySpecs", Finished: true, Orphaned: false, ExitCode: exitCode,
            StartedAt: at ?? DateTimeOffset.UtcNow, Tag: tag, TotalScenarios: 3,
            ScenariosFinished: 3, Passed: passed, Failed: failed,
            PassedOnRetry: passedOnRetry, Indeterminate: indeterminate);

    [Fact]
    public void before_the_first_sweep_a_gate_is_unknown_not_waiting()
    {
        // Nothing observed yet. "No run" and "we have not looked" are different facts, and
        // only the first one means the gate is genuinely outstanding.
        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("unknown");
        gate.Detail.ShouldBe("Bobcat not polled yet");

        // Ready follows the plan-wide rule (not done/missing/running + deps done), so an
        // unknown gate is ready exactly as an unobserved issue node is. Defensible here —
        // if Bobcat is not answering, no suite is running, and launching one IS the action.
        gate.Ready.ShouldBeTrue();
    }

    [Fact]
    public void an_unreachable_bobcat_is_unknown_and_says_why()
    {
        _runs.Upsert(new BobcatObservation([], "Connection refused", DateTimeOffset.UtcNow));

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("unknown");
        gate.Detail.ShouldContain("Connection refused");
        gate.Ready.ShouldBeTrue(); // same plan-wide rule as above
    }

    [Fact]
    public void a_gate_with_no_correlated_run_waits_and_says_how_to_correlate()
    {
        observe(running(Guid.NewGuid(), tag: null)); // uncorrelated run — nobody's evidence

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("waiting");
        gate.Detail.ShouldContain("BOBCAT_RUN_TAG=epic/suite-green");
        gate.RunId.ShouldBeNull();
        gate.Ready.ShouldBeTrue(); // its dependency is done — launching the suite is the work
    }

    [Fact]
    public void a_running_suite_renders_running_without_a_progress_count_and_is_not_ready()
    {
        var runId = Guid.NewGuid();
        observe(running(runId, "epic/suite-green", finished: 1));

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("running");
        // No "1 of 3 finished": the store keeps no count while a run is in flight, so a
        // count here would be the one from the last real change, read as current.
        gate.Detail.ShouldBe("MySpecs running — 3 scenarios");
        gate.RunId.ShouldBe(runId);
        gate.Ready.ShouldBeFalse(); // in flight — dispatching another run is not the move
    }

    [Fact]
    public void exit_zero_is_done_and_a_retried_pass_stays_visible()
    {
        var runId = Guid.NewGuid();
        observe(finished(runId, "epic/suite-green", exitCode: 0, passed: 2, failed: 0, passedOnRetry: 1));

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("done");
        gate.Detail.ShouldBe("MySpecs passed (2 clean, 1 on retry)");
        gate.RunId.ShouldBe(runId);
    }

    [Fact]
    public void a_failed_run_fails_the_gate_and_stays_ready_to_rerun()
    {
        var runId = Guid.NewGuid();
        observe(finished(runId, "epic/suite-green", exitCode: 2, passed: 1, failed: 1, indeterminate: 1));

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("failed");
        gate.Detail.ShouldBe("MySpecs failed (1 failed, 1 indeterminate, exit 2)");
        gate.Ready.ShouldBeTrue(); // re-running the suite is the action
    }

    [Fact]
    public void the_latest_correlated_run_is_the_verdict()
    {
        var earlier = Guid.NewGuid();
        var rerun = Guid.NewGuid();
        observe(
            finished(earlier, "epic/suite-green", exitCode: 1, passed: 1, failed: 2,
                at: DateTimeOffset.UtcNow.AddMinutes(-10)),
            finished(rerun, "epic/suite-green", exitCode: 0, passed: 3, failed: 0));

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("done"); // gates re-run; the current evidence is what counts
        gate.RunId.ShouldBe(rerun);
    }

    [Fact]
    public void an_orphaned_run_proves_nothing_and_fails_the_gate()
    {
        // Orphaning is Bobcat's determination — a run whose publisher died without a
        // RunFinished. critterstack just believes the observation.
        var runId = Guid.NewGuid();
        observe(running(runId, "epic/suite-green") with { Orphaned = true });

        var gate = status().Nodes.Single(x => x.Id == "suite-green");
        gate.Status.ShouldBe("failed");
        gate.Detail.ShouldContain("orphaned");
    }
}
