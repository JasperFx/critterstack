using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#98: a test-run gate's own evidence, and the order the derivation hears it in. A Bobcat run
/// under the gate's tag, then <c>critterstack gate exec</c>, then an agent's assertion where a person allowed
/// one. Each refusal has a test named for the wrong answer it refuses.
/// </summary>
public class GateEvidenceTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private static GateRun run(string? step, int? exitCode, int minutesAgo = 5, string? commit = "abcdef1234567", bool dirty = false)
        => new(Guid.NewGuid(), step, $"dotnet test {step}", commit, dirty, "box", Noon.AddMinutes(-minutesAgo),
            exitCode is null ? null : Noon.AddMinutes(-minutesAgo + 1), exitCode);

    private static GateEvidence evidence(params GateRun[] runs)
        => new() { Id = GateEvidence.KeyFor("epic", "suite-green"), Runs = runs.ToDictionary(x => x.Step ?? "") };

    // ------------------------------------------------------------------- the verdict on its own

    [Fact]
    public void every_step_passing_is_done_and_names_the_commit()
    {
        var verdict = evidence(run("core", 0), run("postgres", 0)).Observed(Noon)!;

        verdict.Status.ShouldBe("done");
        verdict.Detail.ShouldContain("2 steps (core, postgres) passed under critterstack gate exec at abcdef1");
    }

    [Fact]
    public void a_pass_on_an_uncommitted_tree_says_so()
    {
        evidence(run(null, 0, dirty: true)).Observed(Noon)!.Detail.ShouldContain("with uncommitted changes in the tree");
    }

    // ------------------------------------------------------------------- stoat#121: why a run failed

    private static GateRun finished(string? step, int exitCode, string? tail, int seconds = 7)
        => run(step, exitCode) with { Duration = TimeSpan.FromSeconds(seconds), OutputTail = tail };

    [Fact]
    public void a_failed_run_says_how_long_it_ran_and_why()
    {
        var verdict = evidence(finished("http", 1, "Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.\nBuild FAILED."))
            .Observed(Noon)!;

        verdict.Detail.ShouldBe("http exited 1 after 7s: Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'. (critterstack gate exec)");
    }

    [Fact]
    public void a_failed_declared_step_says_why_in_the_detail_and_on_its_chip()
    {
        GateStep[] declared = [new("core", null, null), new("http", null, null)];
        var gate = evidence(run("core", 0), finished("http", 1, "Failed! - Failed: 2, Passed: 1265", seconds: 92));

        gate.Observed(Noon, declared)!.Detail.ShouldBe("step http exited 1 after 1m 32s: Failed! - Failed: 2, Passed: 1265 (critterstack gate exec)");
        gate.StepsAgainst(declared, Noon).Single(x => x.Id == "http").Reason.ShouldBe("exited 1 after 1m 32s: Failed! - Failed: 2, Passed: 1265");
        gate.StepsAgainst(declared, Noon).Single(x => x.Id == "core").Reason.ShouldBeNull();
    }

    [Fact]
    public void a_run_recorded_before_durations_falls_back_to_the_gap_between_its_events()
    {
        evidence(run("core", 2)).Observed(Noon)!.Detail.ShouldBe("core exited 2 after 1m 0s (critterstack gate exec)");
    }

    [Fact]
    public void the_output_tail_never_decides_a_gate()
    {
        // Description only: a passing run that printed an error is done, and a failing one that printed
        // a cheerful summary is failed. The exit code decides, exactly as before.
        evidence(finished(null, 0, "warning: error CS0618 is obsolete\nerror NETSDK1005: oops")).Observed(Noon)!.Status.ShouldBe("done");
        evidence(finished(null, 1, "Passed! - Failed: 0, Passed: 3628")).Observed(Noon)!.Status.ShouldBe("failed");
    }

    // ------------------------------------------------------------------- stoat#122: the command that ran

    [Fact]
    public void a_step_passed_under_another_command_than_declared_never_counts_silently()
    {
        GateStep[] declared = [new("core", null, "dotnet test --project src/CoreTests"), new("http", null, "dotnet test --project src/Http.Tests -f net9.0")];
        var gate = evidence(
            run("core", 0) with { Command = "dotnet test --project src/CoreTests" },
            run("http", 0) with { Command = "dotnet test --project src/Http.Tests -f net10.0" });

        var verdict = gate.Observed(Noon, declared)!;
        verdict.Status.ShouldBe("failed");
        verdict.Detail.ShouldBe("step http ran a different command than declared — ran `dotnet test --project src/Http.Tests -f net10.0`, "
                                + "declared `dotnet test --project src/Http.Tests -f net9.0`: run the declared command, or edit the step to accept what ran");

        var http = gate.StepsAgainst(declared, Noon).Single(x => x.Id == "http");
        http.State.ShouldBe("mismatch");
        http.Reason.ShouldStartWith("step http ran a different command than declared");
    }

    [Fact]
    public void editing_the_step_to_what_ran_is_how_a_person_accepts_it()
    {
        GateStep[] accepted = [new("http", null, "dotnet test --project src/Http.Tests -f net10.0")];

        evidence(run("http", 0) with { Command = "dotnet test --project src/Http.Tests -f net10.0" }).Observed(Noon, accepted)!.Status.ShouldBe("done");
    }

    // ------------------------------------------------------------------- stoat#111: the commit a pass proves

    [Fact]
    public void every_run_passing_on_one_clean_commit_proves_that_commit()
    {
        evidence(run("core", 0), run("postgres", 0)).Observed(Noon)!.ProvenAt.ShouldBe("abcdef1234567");
    }

    [Fact]
    public void a_pass_on_an_uncommitted_tree_never_proves_a_commit()
    {
        // The tree that ran green is not the commit: the dirty part is exactly what no commit carries.
        evidence(run("core", 0), run("postgres", 0, dirty: true)).Observed(Noon)!.ProvenAt.ShouldBeNull();
    }

    [Fact]
    public void passes_on_two_different_commits_never_prove_either()
    {
        evidence(run("core", 0), run("postgres", 0, commit: "9999999999999")).Observed(Noon)!.ProvenAt.ShouldBeNull();
    }

    [Fact]
    public void a_run_that_recorded_no_commit_never_proves_one()
    {
        evidence(run("core", 0), run("postgres", 0, commit: null)).Observed(Noon)!.ProvenAt.ShouldBeNull();
    }

    [Fact]
    public void a_gate_that_is_not_done_proves_nothing()
    {
        evidence(run("core", 0), run("postgres", 3)).Observed(Noon)!.ProvenAt.ShouldBeNull();
    }

    [Fact]
    public void one_failing_step_fails_the_gate_however_many_others_passed()
    {
        var verdict = evidence(run("core", 0), run("postgres", 3)).Observed(Noon)!;

        verdict.Status.ShouldBe("failed");
        verdict.Detail.ShouldContain("postgres exited 3");
    }

    [Fact]
    public void a_step_still_running_holds_the_gate_running()
    {
        evidence(run("core", 0), run("postgres", null)).Observed(Noon)!.Status.ShouldBe("running");
    }

    [Fact]
    public void a_run_that_never_finished_is_not_running_forever()
    {
        // The crashed-agent failure from the other side: no finish ever arrives, and "running" would
        // be the gate's answer for the rest of its life.
        var verdict = evidence(run(null, null, minutesAgo: (int)GateEvidence.RunStaleAfter.TotalMinutes + 30)).Observed(Noon)!;

        verdict.Status.ShouldBe("failed");
        verdict.Detail.ShouldContain("never finished");
    }

    // ------------------------------------------------------------------- stoat#107: a dead exec run

    private static GateRun runningOn(string host, int? pid = 4242)
        => run("core", null, minutesAgo: 2) with { Host = host, Pid = pid, ProcessStartedAt = Noon.AddMinutes(-2) };

    [Fact]
    public void a_run_whose_process_is_gone_is_abandoned_at_once_not_running_until_it_goes_stale()
    {
        // Two minutes old, so the six-hour rule says nothing: only the probe can.
        var cache = new GateEvidenceCache([evidence(runningOn("box"))], Noon,
            gone: r => GateRunLiveness.IsGone(r, "box", (_, _) => false));

        var gate = cache.For("epic", "suite-green")!;
        var verdict = gate.Observed(Noon)!;
        verdict.Status.ShouldBe("failed");
        verdict.Detail.ShouldContain("its critterstack gate exec process is gone");

        // ...and with the step declared, the step reads failed, which leaves the gate ready to run again.
        gate.ObservedSteps([new GateStep("core", null, null)], Noon, null, out _)!.Status.ShouldBe("failed");
        gate.StepsAgainst([new GateStep("core", null, null)], Noon).Single().State.ShouldBe("failed");
    }

    [Fact]
    public void a_run_whose_process_is_alive_is_still_running()
    {
        var cache = new GateEvidenceCache([evidence(runningOn("box"))], Noon,
            gone: r => GateRunLiveness.IsGone(r, "box", (_, _) => true));

        cache.For("epic", "suite-green")!.Observed(Noon)!.Status.ShouldBe("running");
    }

    [Fact]
    public void a_run_on_another_machine_or_without_a_pid_is_never_called_gone()
    {
        // A probe that cannot see the process has learned nothing about it.
        GateRunLiveness.IsGone(runningOn("elsewhere"), "box", (_, _) => false).ShouldBeFalse();
        GateRunLiveness.IsGone(runningOn("box", pid: null), "box", (_, _) => false).ShouldBeFalse();
        GateRunLiveness.IsGone(runningOn("box") with { ExitCode = 0, FinishedAt = Noon }, "box", (_, _) => false).ShouldBeFalse();
    }

    [Fact]
    public async Task the_real_probe_tells_a_live_process_from_a_dead_one_and_from_a_recycled_pid()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var started = new DateTimeOffset(self.StartTime.ToUniversalTime(), TimeSpan.Zero);
        GateRunLiveness.IsAlive(Environment.ProcessId, started).ShouldBeTrue();
        // The same pid with another start time is a recycled pid, not this run's process.
        GateRunLiveness.IsAlive(Environment.ProcessId, started.AddHours(-1)).ShouldBeFalse();

        // Taken before the start: `sh -c true` can be gone before its StartTime is read, and reading it then throws.
        var exitedStart = DateTimeOffset.UtcNow;
        using var exited = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh", "-c true") { UseShellExecute = false })!;
        var pid = exited.Id;
        await exited.WaitForExitAsync(TestContext.Current.CancellationToken);
        GateRunLiveness.IsAlive(pid, exitedStart).ShouldBeFalse();
    }

    [Fact]
    public void no_runs_is_no_verdict()
    {
        evidence().Observed(Noon).ShouldBeNull();
    }

    // ------------------------------------------------------------------- precedence in the derivation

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

    private static NodeStatusView gate(GateEvidence? gateEvidence, BobcatRun? bobcatRun = null, bool assertionsAllowed = false)
    {
        var document = PlanParser.Parse(GatePlan).Document!;
        if (assertionsAllowed)
        {
            document = document with
            {
                AssertionsAllowed = new Dictionary<string, AgentApproval> { ["suite-green"] = new("jeremy", Noon) }
            };
        }

        var plan = new RegisteredPlan("epic", PlanSource.Store, document, null, Noon, []);

        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));

        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation(bobcatRun is null ? [] : [bobcatRun], null, Noon));

        var stores = ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            Gates = new GateEvidenceCache(gateEvidence is null ? [] : [gateEvidence], Noon)
        };

        return PlanStatus.For(plan, stores).Nodes.Single(x => x.Id == "suite-green");
    }

    private static BobcatRun bobcat(int exitCode)
        => new(Guid.NewGuid(), "MySpecs", true, false, exitCode, Noon.AddMinutes(-30), "epic/suite-green", 3, 3,
            exitCode == 0 ? 3 : 2, exitCode == 0 ? 0 : 1, 0, 0);

    [Fact]
    public void a_gate_exec_pass_makes_the_gate_done_as_exec_evidence()
    {
        var node = gate(evidence(run(null, 0)));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_green_gate_exec_run_never_outvotes_a_red_bobcat_run()
    {
        // The stronger evidence wins even when the weaker one is newer: a Bobcat run knows which tests
        // ran, and an exit code does not.
        var node = gate(evidence(run(null, 0, minutesAgo: 1)), bobcat(exitCode: 1));

        node.Status.ShouldBe("failed");
        node.Evidence.ShouldBe("run");
    }

    [Fact]
    public void an_asserted_result_never_turns_a_gate_done_unless_a_person_allowed_it()
    {
        var said = evidence();
        said.Asserted = new GateAssertion(true, "claude", "ran it by hand, all green", Noon);

        var node = gate(said);

        node.Status.ShouldBe("waiting");
        node.Evidence.ShouldBeNull();
        // ...and the claim is still said, so a person can see what the agent thinks.
        node.Detail.ShouldContain("claude asserted it passing, which does not count until a person allows asserted results on this gate");
    }

    [Fact]
    public void an_assertion_a_person_allowed_decides_the_gate_and_says_it_was_not_observed()
    {
        var said = evidence();
        said.Asserted = new GateAssertion(true, "claude", "ran it by hand", Noon);

        var node = gate(said, assertionsAllowed: true);

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("asserted");
        node.Detail.ShouldContain("not observed");
        node.AssertionsAllowed!.By.ShouldBe("jeremy");
    }

    [Fact]
    public void an_allowed_assertion_never_outvotes_an_observed_run()
    {
        var said = evidence(run(null, 3));
        said.Asserted = new GateAssertion(true, "claude", null, Noon);

        var node = gate(said, assertionsAllowed: true);

        node.Status.ShouldBe("failed");
        node.Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_gate_nothing_has_spoken_for_says_both_ways_to_prove_it()
    {
        var node = gate(null);

        node.Status.ShouldBe("waiting");
        node.Detail.ShouldContain("BOBCAT_RUN_TAG=epic/suite-green");
        node.Detail.ShouldContain("critterstack gate exec epic/suite-green -- <command>");
    }
}
