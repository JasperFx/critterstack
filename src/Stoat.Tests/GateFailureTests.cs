using System.Text.Json;
using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;

namespace Stoat.Tests;

/// <summary>
/// A red gate step says what kind of failure it is (build, tests, timeout, mismatch, abandoned) and
/// which tests failed, so a card answers "build or tests, and which?" without a log. The kind is description: the step's state still
/// comes from its exit code and its runs. Which tests is the run receiver's memory, read per load and never stored.
/// </summary>
public class GateFailureTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private const string Plan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
            steps:
              - id: core
                run: dotnet test --project src/CoreTests
              - id: http
                run: dotnet test --project src/HttpTests
        """;

    private const string WholeGatePlan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
        """;

    private const string BuildDied =
        """
          Determining projects to restore...
          All projects are up-to-date for restore.
        /repo/src/CoreTests/OrderTests.cs(14,9): error CS0103: The name 'Ordr' does not exist in the current context [/repo/src/CoreTests/CoreTests.csproj]

        Build FAILED.
            0 Warning(s)
            1 Error(s)
        """;

    private static GateRun exec(string step, int? exitCode, string? tail = null, int startedMinutesAgo = 10, int finishedMinutesAgo = 1,
        string? command = null, TimeSpan? timeout = null)
        => new(Guid.NewGuid(), step == "" ? null : step, command ?? $"dotnet test --project src/{(step == "http" ? "HttpTests" : "CoreTests")}",
            "abcdef1", false, "box", Noon.AddMinutes(-startedMinutesAgo),
            exitCode is null ? null : Noon.AddMinutes(-finishedMinutesAgo), exitCode, OutputTail: tail, Timeout: timeout);

    private static GateEvidence evidence(params GateRun[] runs)
        => new() { Id = GateEvidence.KeyFor("epic", "suite-green"), Runs = runs.ToDictionary(x => x.Step ?? "") };

    private static BobcatRun bobcat(string tag, int exitCode, int failed, int minutesAgo = 5, bool orphaned = false)
        => new(Guid.NewGuid(), "CoreTests", !orphaned, orphaned, orphaned ? null : exitCode, Noon.AddMinutes(-minutesAgo), tag, 120,
            orphaned ? 0 : 120, 120 - failed, orphaned ? null : failed, 0, 0);

    private static string stepTag(string step) => RunTag.ForStep("epic", "suite-green", step);

    private static FailingTestView failing(BobcatRun run, string name, string? message = null) => new(name, message, run.RunId, name);

    private static NodeStatusView gate(GateEvidence? evidence = null, IReadOnlyList<BobcatRun>? runs = null, FailingTestCache? memory = null,
        string planYaml = Plan)
    {
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(planYaml).Document, null, Noon, []);
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(runs ?? [], null, Noon));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = new GitHubStatusCache(),
            Runs = observed,
            Gates = new GateEvidenceCache(evidence is null ? [] : [evidence], Noon),
            FailingTests = memory ?? new FailingTestCache()
        }).Nodes.Single(x => x.Id == "suite-green");
    }

    // ------------------------------------------------------------------- the refused answers

    [Fact]
    public void a_build_that_died_before_any_test_ran_never_reads_as_failing_tests()
    {
        // The compiler error is in the tail; no Bobcat run started inside the exec run's window.
        var withTail = gate(evidence(exec("core", 1, BuildDied), exec("http", 0))).Steps!.Single(x => x.Id == "core");
        withTail.State.ShouldBe("failed");
        withTail.Failure.ShouldBe(GateFailureKinds.Build);
        withTail.FailedTests.ShouldBeNull();
        withTail.Failing.ShouldBeNull();

        // No tail at all, and still no test result inside its window: nothing ran a test anyone heard of.
        var silent = gate(evidence(exec("core", 1))).Steps!.Single(x => x.Id == "core");
        silent.Failure.ShouldBe(GateFailureKinds.Build);

        // A NuGet restore failure is a build too, and so is a gate with no steps whose exec run died the same way.
        gate(evidence(exec("core", 1, "error NU1101: Unable to find package JasperFx. No packages exist with this id")))
            .Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Build);
        var whole = gate(evidence(exec("", 1, BuildDied)), planYaml: WholeGatePlan);
        whole.Status.ShouldBe("failed");
        whole.Failure.ShouldBe(GateFailureKinds.Build);
        whole.FailedTests.ShouldBeNull();
    }

    [Fact]
    public void a_steps_failure_kind_never_decides_the_gate()
    {
        // Three red steps that differ only in what kind of red they are: the gate, the steps' states and readiness are the same.
        var core = bobcat(stepTag("core"), 1, failed: 12, minutesAgo: 8);
        var asTests = gate(evidence(exec("core", 1), exec("http", 0)), [core],
            new FailingTestCache([[failing(core, "Orders/an order ships")]]));
        var asBuild = gate(evidence(exec("core", 1, BuildDied), exec("http", 0)));
        var asTimeout = gate(evidence(exec("core", 124, timeout: TimeSpan.FromMinutes(20)), exec("http", 0)));

        asTests.Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Tests);
        asBuild.Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Build);
        asTimeout.Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Timeout);
        foreach (var node in new[] { asTests, asBuild, asTimeout })
        {
            node.Status.ShouldBe("failed");
            node.Ready.ShouldBe(asTests.Ready);
            node.Steps!.Select(x => x.State).ShouldBe(["failed", "passed"]);
            node.Failure.ShouldBeNull("a gate with steps says it per step");
        }

        // Memory naming failing tests for a run that exited green never turns its step red, and a green step has no kind.
        var green = bobcat(stepTag("core"), 0, failed: 0, minutesAgo: 8);
        var passed = gate(evidence(exec("core", 0), exec("http", 0)), [green],
            new FailingTestCache([[failing(green, "Orders/a test someone said failed")]]));
        passed.Status.ShouldBe("done");
        passed.Steps!.ShouldAllBe(x => x.State == "passed" && x.Failure == null && x.Failing == null);
    }

    [Fact]
    public void the_failing_tests_on_a_card_are_never_stored()
    {
        var core = bobcat(stepTag("core"), 1, failed: 2, minutesAgo: 8);
        var stored = evidence(exec("core", 1), exec("http", 0));
        var memory = new FailingTestCache([[failing(core, "Orders/an order ships", "Expected 6, got 8"), failing(core, "Orders/a refund")]]);

        // The same store with and without the receiver's memory: the kind and the count are the store's, the names are memory's alone.
        var remembered = gate(stored, [core], memory).Steps!.Single(x => x.Id == "core");
        var forgotten = gate(stored, [core]).Steps!.Single(x => x.Id == "core");

        remembered.Failure.ShouldBe(GateFailureKinds.Tests);
        remembered.FailedTests.ShouldBe(2);
        remembered.Failing!.Select(x => (x.Name, x.Message)).ShouldBe([("Orders/an order ships", "Expected 6, got 8"), ("Orders/a refund", null)]);
        forgotten.Failure.ShouldBe(GateFailureKinds.Tests);
        forgotten.FailedTests.ShouldBe(2);
        forgotten.Failing.ShouldBeNull();

        // Nothing the store keeps has anywhere to put them: the gate's stream snapshot and the Bobcat run as it is recorded.
        JsonSerializer.Serialize(stored).ShouldNotContain("Orders/");
        foreach (var type in new[] { typeof(GateEvidence), typeof(GateRun), typeof(GateRunStarted), typeof(GateRunFinished), typeof(BobcatRun), typeof(Stoat.Coordination.Observations.BobcatRunsState) })
        {
            type.GetProperties().ShouldNotContain(x => x.PropertyType == typeof(FailingTestView)
                || typeof(IEnumerable<FailingTestView>).IsAssignableFrom(x.PropertyType), $"{type.Name} must not store failing tests");
        }
    }

    // ------------------------------------------------------------------- each kind

    [Fact]
    public void a_run_with_failed_scenarios_reads_as_tests_with_its_count_and_the_first_five_on_a_card()
    {
        var core = bobcat(stepTag("core"), 1, failed: 7, minutesAgo: 8);
        var seven = Enumerable.Range(1, 7).Select(i => failing(core, $"Orders/test {i}", $"message {i}")).ToList();
        var memory = new FailingTestCache([seven]);

        var step = gate(evidence(exec("core", 1), exec("http", 0)), [core], memory).Steps!.Single(x => x.Id == "core");
        step.Failure.ShouldBe(GateFailureKinds.Tests);
        step.FailedTests.ShouldBe(7);
        step.Failing!.Count.ShouldBe(GateFailures.OnCard);

        // The zoom's read: the same memory, every one listed.
        gate(evidence(exec("core", 1), exec("http", 0)), [core], memory.Unbounded())
            .Steps!.Single(x => x.Id == "core").Failing!.Select(x => x.Name).ShouldBe(seven.Select(x => x.Name));
    }

    [Fact]
    public void a_failing_test_in_the_output_wins_over_the_msbuild_error_that_wraps_it()
    {
        // A test task that failed ends on MSB4181/MSB3073 or a bare ": error :" line; the run said which tests failed, so it is tests.
        var core = bobcat(stepTag("core"), 1, failed: 3, minutesAgo: 8);
        var tail = "/usr/share/dotnet/sdk/Microsoft.TestPlatform.targets(48,5): error MSB4181: The \"VSTestTask\" task returned false but did not log an error.";
        gate(evidence(exec("core", 1, tail), exec("http", 0)), [core]).Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Tests);

        // With no Bobcat run, MSB4181 alone is not taken for a build error, and the summary above it says tests.
        var summary = "Failed!  - Failed:     3, Passed:   117, Skipped:     0, Total:   120, Duration: 41 s - CoreTests.dll (net10.0)\n" + tail;
        var step = gate(evidence(exec("core", 1, summary), exec("http", 0))).Steps!.Single(x => x.Id == "core");
        step.Failure.ShouldBe(GateFailureKinds.Tests);
        step.FailedTests.ShouldBe(3);
    }

    [Fact]
    public void a_microsoft_testing_platform_summary_reads_as_tests()
    {
        GateOutput.TestsFailed("Test run summary: Failed! - bin/Debug/net10.0/CoreTests.dll (net10.0|arm64)\n  total: 120\n  failed: 4\n  succeeded: 116", out var count)
            .ShouldBeTrue();
        count.ShouldBe(4);
        GateOutput.TestsFailed("Test run summary: Passed!\n  total: 120\n  failed: 0", out _).ShouldBeFalse();
        GateOutput.TestsFailed(BuildDied, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("src/A.cs(1,1): error CS0246: The type or namespace name 'Foo' could not be found", true)]
    [InlineData("error NETSDK1005: Assets file doesn't have a target for 'net11.0'", true)]
    [InlineData("MSBUILD : error MSB1009: Project file does not exist.", true)]
    [InlineData("error MSB4181: The \"VSTestTask\" task returned false but did not log an error.", false)]
    [InlineData("build.cs(12,1): error MSB3073: The command \"dotnet test\" exited with code 1.", false)]
    [InlineData("Assert.Equal() Failure: Values differ", false)]
    public void a_build_error_is_a_compiler_msbuild_nuget_or_sdk_error_by_its_code(string line, bool build)
        => GateOutput.BuildError(line).ShouldBe(build);

    [Fact]
    public void a_step_killed_at_its_timeout_reads_as_timeout()
    {
        var step = gate(evidence(exec("core", 124, "  passed: 80", timeout: TimeSpan.FromMinutes(20)), exec("http", 0))).Steps!.Single(x => x.Id == "core");
        step.State.ShouldBe("failed");
        step.Failure.ShouldBe(GateFailureKinds.Timeout);
    }

    [Fact]
    public void a_pass_under_another_command_reads_as_mismatch_and_a_vanished_run_as_abandoned()
    {
        gate(evidence(exec("core", 0, command: "dotnet test"), exec("http", 0))).Steps!.Single(x => x.Id == "core").Failure
            .ShouldBe(GateFailureKinds.Mismatch);

        var gone = exec("core", null, startedMinutesAgo: 60 * 7);
        gate(evidence(gone, exec("http", 0))).Steps!.Single(x => x.Id == "core").Failure.ShouldBe(GateFailureKinds.Abandoned);
    }

    [Fact]
    public void a_step_that_ran_a_bobcat_gate_lists_the_failing_tests_of_its_red_units_only()
    {
        var red = new BobcatRun(Guid.NewGuid(), "CoreTests", true, false, 1, Noon.AddMinutes(-8), $"{stepTag("core")}/CoreTests.net10.0", 50, 50, 48, 2, 0, 0);
        var green = new BobcatRun(Guid.NewGuid(), "CoreTests", true, false, 0, Noon.AddMinutes(-8), $"{stepTag("core")}/CoreTests.net9.0", 50, 50, 50, 0, 0, 0);
        var memory = new FailingTestCache([[failing(red, "Orders/a"), failing(red, "Orders/b")], [failing(green, "Orders/not red here")]]);

        var step = gate(evidence(exec("core", 1), exec("http", 0)), [red, green], memory).Steps!.Single(x => x.Id == "core");
        step.Failure.ShouldBe(GateFailureKinds.Tests);
        step.FailedTests.ShouldBe(2);
        step.Failing!.Select(x => x.Name).ShouldBe(["Orders/a", "Orders/b"]);
    }

    [Fact]
    public void a_gate_with_no_steps_says_it_on_the_gate_from_its_own_run()
    {
        var run = bobcat("epic/suite-green", 1, failed: 3);
        var node = gate(runs: [run], memory: new FailingTestCache([[failing(run, "Orders/a", "boom")]]), planYaml: WholeGatePlan);

        node.Status.ShouldBe("failed");
        node.Failure.ShouldBe(GateFailureKinds.Tests);
        node.FailedTests.ShouldBe(3);
        node.Failing!.Single().Message.ShouldBe("boom");

        var orphaned = gate(runs: [bobcat("epic/suite-green", 0, 0, orphaned: true)], planYaml: WholeGatePlan);
        orphaned.Failure.ShouldBe(GateFailureKinds.Abandoned);

        gate(runs: [bobcat("epic/suite-green", 0, 0)], planYaml: WholeGatePlan).Failure.ShouldBeNull();
    }

    // ------------------------------------------------------------------- reading the receiver's memory

    private static readonly Guid runId = Guid.Parse("9a1f1a1e-0000-0000-0000-000000000269");

    private static RunProjection fold(params MonitorEvent[] events)
    {
        var projection = new RunProjection(runId);
        foreach (var @event in events) projection.Apply(@event);
        return projection;
    }

    [Fact]
    public void a_failing_test_with_no_message_is_its_name_alone()
    {
        // A supervised suite's forwarded test carries no message until JasperFx/bobcat#825, and its uid is the worker's test id.
        var run = fold(
            new RunStarted(runId, "CoreTests", "/repo", "main", "supervised", Noon, 3),
            new TestFinished(runId, "cbdeeef1d7f2", "CoreTests.OrderTests.an_order_ships", "Failed", 12, 1, Noon),
            new ScenarioStarted(runId, "Orders/a refund", "Orders", "a refund", 1, Noon),
            new ScenarioFinished(runId, "Orders/a refund", "Failed", 1, 30, "Expected 6\n  but was 8"),
            new ScenarioStarted(runId, "Orders/a pass", "Orders", "a pass", 1, Noon),
            new ScenarioFinished(runId, "Orders/a pass", "CleanPass", 1, 30, null));

        GateFailures.From(run).Select(x => (x.Name, x.Message, x.Uid)).ShouldBe(
        [
            ("Orders/a refund", "Expected 6", "Orders/a refund"),
            ("CoreTests.OrderTests.an_order_ships", null, "cbdeeef1d7f2")
        ], ignoreOrder: true);
    }

    [Fact]
    public void a_theorys_failing_rows_are_one_entry_under_its_method()
    {
        MonitorEvent[] events =
        [
            new RunStarted(runId, "CoreTests", "/repo", "main", "in-process", Noon, 2),
            new ScenarioStarted(runId, "Orders/totals(1)", "Orders", "totals(1)", 1, Noon, ParentSpecId: "Orders/totals"),
            new ScenarioFinished(runId, "Orders/totals(1)", "Failed", 1, 30, "Expected 1", ParentSpecId: "Orders/totals"),
            new ScenarioStarted(runId, "Orders/totals(2)", "Orders", "totals(2)", 1, Noon, ParentSpecId: "Orders/totals"),
            new ScenarioFinished(runId, "Orders/totals(2)", "Failed", 1, 30, "Expected 2", ParentSpecId: "Orders/totals")
        ];
        var rows = new RunRows();
        rows.Observe(events);

        GateFailures.From(fold(events), rows).Single().ShouldBe(new FailingTestView("Orders/totals", "Expected 1", runId, "Orders/totals"));
    }

    [Fact]
    public void the_cache_reads_a_run_once_per_load_and_only_when_asked()
    {
        var reads = 0;
        var cache = new FailingTestCache(id => { reads++; return [new FailingTestView("Orders/a", null, id, "Orders/a")]; });
        reads.ShouldBe(0);

        cache.For([runId]).ShouldNotBeNull();
        cache.Unbounded().Count([runId]).ShouldBe(1);
        reads.ShouldBe(1);
    }
}
