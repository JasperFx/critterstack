using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#99: a test-run gate's declared steps, and its live progress. With steps declared, the gate
/// is done only when EVERY one has passed under its own <c>--step</c>; a running Bobcat run's count
/// comes from memory and is never stored.
/// </summary>
public class GateStepsTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);

    private const string Plan =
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
            steps:
              - id: core
                title: CoreTests
                run: dotnet test --project src/CoreTests
              - id: postgres
                run: dotnet test --project src/PostgresqlTests
              - id: docs
            depends_on: [build-it]
        """;

    // ------------------------------------------------------------------- authoring

    private static PlanParseResult parse(string nodeYaml)
        => PlanParser.Parse($"""
            schema: 1
            plan: epic
            nodes:
            {nodeYaml}
            """);

    [Fact]
    public void a_gate_carries_its_declared_steps_in_order()
    {
        var gate = PlanParser.Parse(Plan).Document!.FindNode("suite-green")!;

        gate.Steps.Select(x => x.Id).ShouldBe(["core", "postgres", "docs"]);
        gate.Steps[0].ShouldBe(new GateStep("core", "CoreTests", "dotnet test --project src/CoreTests"));
        gate.Steps[2].ShouldBe(new GateStep("docs", null, null));
    }

    // ------------------------------------------------------------------- stoat#154: repo on the gate, cwd / env / timeout on a step

    [Fact]
    public void a_gate_may_name_the_repository_its_steps_run_in_by_alias_or_in_full()
    {
        var document = PlanParser.Parse("""
            schema: 1
            plan: train
            repos:
              wolverine: JasperFx/wolverine
            nodes:
              - id: wolverine-green
                kind: test-run-gate
                repo: wolverine
              - id: marten-green
                kind: test-run-gate
                repo: JasperFx/marten
              - id: anywhere
                kind: test-run-gate
            """).Document!;

        document.FindNode("wolverine-green")!.Repo.ShouldBe("JasperFx/wolverine");
        document.FindNode("marten-green")!.Repo.ShouldBe("JasperFx/marten");
        document.FindNode("anywhere")!.Repo.ShouldBeNull();
    }

    [Theory]
    [InlineData("person", "title: Do it")]
    [InlineData("slice", "pattern: command")]
    [InlineData("review", "title: Review it")]
    public void a_repo_is_still_refused_on_the_kinds_that_have_no_checkout(string kind, string fields)
    {
        parse($"""
              - id: node
                kind: {kind}
                repo: JasperFx/stoat
                {fields}
            """).Errors.ShouldContain("node 'node': 'repo' does not apply to this node kind");
    }

    [Fact]
    public void a_step_carries_its_cwd_env_and_timeout_in_either_duration_form()
    {
        var gate = parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: http
                    run: dotnet test --project Wolverine.Http.Tests -f net9.0
                    cwd: src/Http/
                    env:
                      CI_JOB_NAME: http
                      ConnectionStrings__postgres: Host=localhost;Port=5433
                    timeout: 20m
                  - id: core
                    run: dotnet test --project src/Testing/CoreTests
                    timeout: 00:45:00
                  - id: docs
            """).Document!.FindNode("gate")!;

        var http = gate.Steps[0];
        http.Cwd.ShouldBe("src/Http/");
        http.Env!.Keys.ShouldBe(["CI_JOB_NAME", "ConnectionStrings__postgres"]);
        http.Env["ConnectionStrings__postgres"].ShouldBe("Host=localhost;Port=5433");
        http.Timeout.ShouldBe(TimeSpan.FromMinutes(20));
        http.ShouldBe(new GateStep("http", null, "dotnet test --project Wolverine.Http.Tests -f net9.0", "src/Http/",
            new Dictionary<string, string> { ["ConnectionStrings__postgres"] = "Host=localhost;Port=5433", ["CI_JOB_NAME"] = "http" }, TimeSpan.FromMinutes(20)));

        gate.Steps[1].Timeout.ShouldBe(TimeSpan.FromMinutes(45));
        gate.Steps[2].ShouldBe(new GateStep("docs", null, null));
    }

    [Fact]
    public void a_step_setting_the_run_tag_itself_is_refused_since_stoat_stamps_it()
    {
        parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: http
                    env:
                      BOBCAT_RUN_TAG: mine/anything
            """).Errors.ShouldContain("node 'gate': step 'http' env sets BOBCAT_RUN_TAG, which Stoat stamps itself as {plan}/{node}/{step}");
    }

    [Fact]
    public void a_steps_bad_cwd_env_name_and_timeout_are_all_reported_at_once()
    {
        var errors = parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: http
                    cwd: ../elsewhere
                    env:
                      1BAD: x
                      NO_VALUE:
                    timeout: soon
                  - id: zero
                    timeout: 0s
            """).Errors;

        errors.ShouldContain("node 'gate': step 'http' cwd '../elsewhere' must not contain empty, '.' or '..' segments");
        errors.ShouldContain("node 'gate': step 'http' env '1BAD' is not an environment variable name (letters, digits and '_', not starting with a digit)");
        errors.ShouldContain("node 'gate': step 'http' env 'NO_VALUE' has no value — write \"\" for an empty one");
        errors.ShouldContain("node 'gate': step 'http' timeout 'soon' is not a duration (20m, 90s, 1h30m or 00:20:00)");
        errors.ShouldContain("node 'gate': step 'zero' timeout '0s' must be more than zero");
        parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: http
                    cwd: /abs/path
            """).Errors.ShouldContain("node 'gate': step 'http' cwd '/abs/path' must be a path relative to the repository root, with forward slashes");
    }

    [Fact]
    public void a_steps_fields_round_trip_through_the_wire_shape_with_the_timeout_in_its_canonical_form()
    {
        var gate = parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: http
                    cwd: src/Http
                    env:
                      B: "2"
                      A: "1"
                    timeout: 01:30:00
            """).Document!.FindNode("gate")!;

        var spec = PlanParser.ToSpec(gate).Steps!.Single();
        spec.Cwd.ShouldBe("src/Http");
        spec.Env!.Keys.ShouldBe(["A", "B"]);
        spec.Timeout.ShouldBe("1h30m");

        var again = PlanParser.BuildNode(PlanParser.ToSpec(gate), new Dictionary<string, string>(), [])!;
        PlanParser.SameNode(gate, again).ShouldBeTrue();
    }

    [Fact]
    public void a_timed_out_step_fails_the_gate_with_a_verdict_that_says_so()
    {
        var timedOut = run("postgres", GateExec.TimeoutExitCode) with { Timeout = TimeSpan.FromMinutes(20), Duration = TimeSpan.FromMinutes(20) };
        var node = gate(evidence(run("core", 0), timedOut));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldBe("step postgres timed out (limit 20m) after 20m 0s (stoat gate exec)");
        node.Steps!.Single(x => x.Id == "postgres").Reason.ShouldBe("timed out (limit 20m) after 20m 0s");
    }

    [Fact]
    public void steps_belong_to_a_gate_and_nothing_else()
    {
        parse("""
              - id: slice
                kind: slice
                pattern: command
                steps:
                  - id: core
            """).Errors.ShouldContain(x => x.Contains("'steps' does not apply to this node kind"));
    }

    [Theory]
    [InlineData("core step")]   // a space cannot ride a --step argument
    [InlineData("")]
    public void a_step_id_a_command_line_cannot_carry_is_refused(string id)
    {
        parse($"""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: "{id}"
            """).Errors.ShouldContain(x => x.Contains("must be letters, digits"));
    }

    [Fact]
    public void two_steps_with_one_id_are_refused_or_one_steps_evidence_would_stand_for_the_other()
    {
        parse("""
              - id: gate
                kind: test-run-gate
                steps:
                  - id: core
                  - id: core
            """).Errors.ShouldContain(x => x.Contains("step 'core' is declared twice"));
    }

    // ------------------------------------------------------------------- the verdict against declared steps

    // The command each declared step runs, as an agent following the prompt runs it: since stoat#122 a run of
    // anything else does not pass its step.
    private static GateRun run(string step, int? exitCode)
        => new(Guid.NewGuid(), step, step switch
            {
                "core" => "dotnet test --project src/CoreTests",
                "postgres" => "dotnet test --project src/PostgresqlTests",
                _ => $"dotnet test {step}"
            }, "abcdef1", false, "box", Noon.AddMinutes(-5),
            exitCode is null ? null : Noon.AddMinutes(-4), exitCode);

    // The same gate with no steps declared: the one shape a Bobcat run under the gate's own tag still decides (stoat#153).
    private const string WholeGatePlan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
        """;

    private static NodeStatusView gate(GateEvidence? evidence = null, BobcatRun? bobcatRun = null, LiveRunProgress? live = null, string planYaml = Plan)
    {
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(planYaml).Document, null, Noon, []);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation(bobcatRun is null ? [] : [bobcatRun], null, Noon));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            Gates = new GateEvidenceCache(evidence is null ? [] : [evidence], Noon),
            LiveRuns = new LiveRunCache(live is null ? [] : [live])
        }).Nodes.Single(x => x.Id == "suite-green");
    }

    private static GateEvidence evidence(params GateRun[] runs)
        => new() { Id = GateEvidence.KeyFor("epic", "suite-green"), Runs = runs.ToDictionary(x => x.Step!) };

    [Fact]
    public void two_of_three_steps_passing_is_not_done_and_names_the_one_not_run()
    {
        var node = gate(evidence(run("core", 0), run("postgres", 0)));

        node.Status.ShouldBe("waiting");
        node.Detail.ShouldBe("2 of 3 steps passed under stoat gate exec; not run yet: docs");
        node.Steps!.Select(x => (x.Id, x.State)).ShouldBe([("core", "passed"), ("postgres", "passed"), ("docs", "pending")]);
    }

    [Fact]
    public void every_declared_step_passing_is_done()
    {
        var node = gate(evidence(run("core", 0), run("postgres", 0), run("docs", 0)));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("exec");
        node.Detail.ShouldStartWith("all 3 steps passed under stoat gate exec at abcdef1");
    }

    [Fact]
    public void every_declared_step_passing_on_one_clean_commit_puts_that_commit_on_the_node()
    {
        // stoat#111: the runner compares it with the node branch's tip.
        gate(evidence(run("core", 0), run("postgres", 0), run("docs", 0))).ProvenAt.ShouldBe("abcdef1");
    }

    [Fact]
    public void a_failing_step_fails_the_gate_even_with_steps_still_to_run()
    {
        var node = gate(evidence(run("core", 0), run("postgres", 2)));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("step postgres exited 2");
        node.Steps!.Single(x => x.Id == "postgres").ExitCode.ShouldBe(2);
    }

    [Fact]
    public void an_undeclared_step_never_stands_in_for_a_declared_one()
    {
        // Only the declared steps count: an agent running some other --step proves none of them.
        gate(evidence(run("core", 0), run("postgres", 0), run("something-else", 0))).Status.ShouldBe("waiting");
    }

    [Fact]
    public void a_gate_with_steps_and_no_runs_says_how_to_run_each_step()
    {
        var node = gate();

        node.Steps!.ShouldAllBe(x => x.State == "pending");
        node.Detail.ShouldContain("run each of its 3 steps through `stoat gate exec epic/suite-green --step <id> -- <command>`");
    }

    // ------------------------------------------------------------------- live progress (memory, never stored)

    private static BobcatRun running(Guid runId)
        => new(runId, "CoreTests", Finished: false, Orphaned: false, ExitCode: null, Noon.AddMinutes(-5), "epic/suite-green",
            TotalScenarios: 120, ScenariosFinished: 0, Passed: null, Failed: null, PassedOnRetry: null, Indeterminate: null);

    // On a gate with no steps: a run under the bare tag decides nothing for a gate that declares them (stoat#153, below).
    [Fact]
    public void a_running_gate_carries_its_live_count_back_from_the_run_console()
    {
        var runId = Guid.NewGuid();
        var node = gate(bobcatRun: running(runId), live: new LiveRunProgress(runId, 37, 120, 4, 2, "Outbox/flushes on a stale owner"), planYaml: WholeGatePlan);

        node.Status.ShouldBe("running");
        node.Detail.ShouldBe("CoreTests running — 37 of 120 finished, 2 stalled; longest now: Outbox/flushes on a stale owner");
        node.Progress!.Done.ShouldBe(37);
    }

    [Fact]
    public void with_no_run_console_in_the_process_a_running_gate_still_says_it_is_running()
    {
        var node = gate(bobcatRun: running(Guid.NewGuid()), planYaml: WholeGatePlan);

        node.Detail.ShouldBe("CoreTests running — 120 scenarios");
        node.Progress.ShouldBeNull();
    }

    // ------------------------------------------------------------------- the runner's prompt

    [Fact]
    public void the_gate_prompt_wraps_each_steps_command_so_its_run_is_one_the_gate_can_see()
    {
        var text = RunPlanCommand.gatePrompt("epic", new SpawnAgent("suite-green", 1),
            new RunnerNode("suite-green", "test-run-gate", "waiting", true, null, Title: "Everything green",
                Steps: [new RunnerStep("core", "CoreTests", "dotnet test --project src/CoreTests", "passed"),
                        new RunnerStep("postgres", null, "dotnet test --project src/PostgresqlTests", "pending"),
                        new RunnerStep("docs", null, null, "pending")]),
            "/code/x", "stoat/epic/suite-green");

        text.ShouldContain("This gate is 3 declared steps, and it is done only when EVERY one has passed");
        text.ShouldContain("- core (CoreTests): already passed");
        text.ShouldContain("- postgres: stoat gate exec --step postgres -- dotnet test --project src/PostgresqlTests");
        text.ShouldContain("- docs: run it through `stoat gate exec --step docs -- <command>`");
    }

    [Fact]
    public void the_gate_prompt_offers_gate_run_for_the_steps_still_to_pass_that_declare_a_command()
    {
        // stoat#167: core passed and docs declares no command, so gate run is offered for postgres alone.
        var some = RunPlanCommand.GateSteps([
            new RunnerStep("core", null, "dotnet test --project src/CoreTests", "passed"),
            new RunnerStep("postgres", null, "dotnet test --project src/PostgresqlTests", "pending"),
            new RunnerStep("docs", null, null, "pending")]);
        some.ShouldContain("`stoat gate run --step postgres` runs that step exactly as above");
        some.ShouldContain("publishes one run per unit under the step; every unit must pass");

        var every = RunPlanCommand.GateSteps([
            new RunnerStep("core", null, "dotnet test --project src/CoreTests", "failed"),
            new RunnerStep("postgres", null, "dotnet test --project src/PostgresqlTests", "pending")]);
        every.ShouldContain("`stoat gate run` runs those steps exactly as above (add `--parallel <n>`");

        RunPlanCommand.GateSteps([new RunnerStep("docs", null, null, "pending")]).ShouldNotContain("stoat gate run");
    }

    [Fact]
    public void the_gate_prompt_puts_a_steps_cwd_env_and_timeout_on_its_exec_line_quoted_where_the_shell_needs_it()
    {
        // stoat#154: the agent's command line and the plan agree, and Stoat still stamps the tag itself.
        var text = RunPlanCommand.GateSteps([
            new RunnerStep("http", null, "dotnet test --project Wolverine.Http.Tests -f net9.0", "pending",
                "src/Http", new Dictionary<string, string> { ["CI_JOB_NAME"] = "http tests", ["ConnectionStrings__postgres"] = "Host=localhost;Port=5433" },
                TimeSpan.FromMinutes(20)),
            new RunnerStep("docs", null, null, "pending", Timeout: TimeSpan.FromSeconds(90))]);

        text.ShouldContain("- http: stoat gate exec --step http --cwd src/Http --env 'CI_JOB_NAME=http tests' "
                           + "--env 'ConnectionStrings__postgres=Host=localhost;Port=5433' --timeout 20m -- dotnet test --project Wolverine.Http.Tests -f net9.0");
        text.ShouldContain("- docs: run it through `stoat gate exec --step docs --timeout 1m30s -- <command>`");
    }

    // ------------------------------------------------------------------- per-step Bobcat runs (stoat#99)

    // Three minutes ago by default: newer than the exec runs `run` records, which start five minutes ago.
    private static BobcatRun stepRun(string step, int exitCode, bool finished = true, int minutesAgo = 3)
        => new(Guid.NewGuid(), $"{step}-suite", finished, false, finished ? exitCode : null, Noon.AddMinutes(-minutesAgo),
            RunTag.ForStep("epic", "suite-green", step), 10, finished ? 10 : 0, null, null, null, null);

    private static NodeStatusView gateWithRuns(GateEvidence? evidence, params BobcatRun[] runs)
    {
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(Plan).Document, null, Noon, []);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(runs, null, Noon));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = observed,
            Gates = new GateEvidenceCache(evidence is null ? [] : [evidence], Noon)
        }).Nodes.Single(x => x.Id == "suite-green");
    }

    // ------------------------------------------------------------------- the zoom view's steps (stoat#157)

    [Fact]
    public void every_step_carries_the_exact_command_that_runs_it_again_under_its_gate()
    {
        var node = gate();

        node.Steps!.Select(x => x.Rerun).ShouldBe([
            "stoat gate exec epic/suite-green --step core -- dotnet test --project src/CoreTests",
            "stoat gate exec epic/suite-green --step postgres -- dotnet test --project src/PostgresqlTests",
            // A step that declares no command has no exact re-run; the prompt gives the shape instead.
            null
        ]);
    }

    [Fact]
    public void a_steps_rerun_command_carries_its_declared_cwd_env_and_timeout()
    {
        // stoat#154's flags, spelled by GateExec.Flags exactly as the runner's prompt spells them.
        const string withFlags =
            """
            schema: 1
            plan: epic
            nodes:
              - id: suite-green
                kind: test-run-gate
                steps:
                  - id: core
                    run: dotnet test --project src/CoreTests
                    cwd: src/Wolverine
                    env:
                      DB: postgres
                    timeout: 20m
            """;

        var core = gate(planYaml: withFlags).Steps!.Single();

        core.Rerun.ShouldBe($"stoat gate exec epic/suite-green --step core{GateExec.Flags("src/Wolverine", new Dictionary<string, string> { ["DB"] = "postgres" }, TimeSpan.FromMinutes(20))} -- dotnet test --project src/CoreTests");
        core.Rerun.ShouldContain("--cwd src/Wolverine");
        core.Rerun.ShouldContain("--timeout 20m");
    }

    [Fact]
    public void a_step_killed_at_its_timeout_fails_and_says_it_timed_out()
    {
        var killed = run("core", 137) with { Timeout = TimeSpan.FromMinutes(20), Duration = TimeSpan.FromMinutes(20) };
        var node = gate(evidence(killed, run("postgres", 1)));

        var core = node.Steps!.Single(x => x.Id == "core");
        core.State.ShouldBe("failed");
        core.TimedOut.ShouldBeTrue();
        core.Reason.ShouldStartWith("timed out (limit 20m)");
        node.Steps!.Single(x => x.Id == "postgres").TimedOut.ShouldBeFalse();
    }

    [Fact]
    public void a_finished_exec_step_carries_how_long_it_took_and_a_pending_one_nothing()
    {
        // `run` starts five minutes before noon and finishes four minutes before: a minute.
        var node = gate(evidence(run("core", 0)));

        node.Steps!.Single(x => x.Id == "core").DurationMs.ShouldBe(60_000);
        node.Steps!.Single(x => x.Id == "postgres").DurationMs.ShouldBeNull();
    }

    [Fact]
    public void a_step_running_in_bobcat_carries_that_runs_live_count_with_its_verdict_split()
    {
        var running = stepRun("postgres", 0, finished: false);
        var live = new LiveRunProgress(running.RunId, 37, 120, 4, 0, "Outbox/flushes",
            Passed: 35, Failed: 2, Retried: 1, WorkersBusy: 4, ElapsedMs: 90_000);
        var node = gateWithLiveRuns(evidence(run("core", 0)), live, running);

        node.Status.ShouldBe("running");
        var postgres = node.Steps!.Single(x => x.Id == "postgres");
        postgres.State.ShouldBe("running");
        postgres.Progress.ShouldBe(live);
        // A finished step's run is not in flight, so it carries no count: its verdict speaks.
        node.Steps!.Single(x => x.Id == "core").Progress.ShouldBeNull();
    }

    [Fact]
    public void an_exec_step_that_started_and_never_finished_says_so_on_the_step()
    {
        var gone = run("core", null) with { Pid = 4242, ProcessStartedAt = Noon.AddMinutes(-5), Host = Environment.MachineName };
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(Plan).Document, null, Noon, []);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([], null, Noon));

        var node = PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            Gates = new GateEvidenceCache([evidence(gone)], Noon, _ => true)
        }).Nodes.Single(x => x.Id == "suite-green");

        var core = node.Steps!.Single(x => x.Id == "core");
        core.State.ShouldBe("failed");
        core.Reason.ShouldBe("never finished — its stoat gate exec process is gone");
    }

    private static NodeStatusView gateWithLiveRuns(GateEvidence? evidence, LiveRunProgress live, params BobcatRun[] runs)
    {
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(Plan).Document, null, Noon, []);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(runs, null, Noon));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = observed,
            Gates = new GateEvidenceCache(evidence is null ? [] : [evidence], Noon),
            LiveRuns = new LiveRunCache([live])
        }).Nodes.Single(x => x.Id == "suite-green");
    }

    [Fact]
    public void a_steps_own_bobcat_run_outranks_its_exit_code_either_way()
    {
        // The exec exit code said 0, but the Bobcat run under the step's tag knows a test failed.
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 0), run("docs", 0)), stepRun("postgres", exitCode: 1));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("step postgres failed its Bobcat run");
        var postgres = node.Steps!.Single(x => x.Id == "postgres");
        postgres.Evidence.ShouldBe("run");
        postgres.RunId.ShouldNotBeNull();
        node.Steps!.Single(x => x.Id == "core").Evidence.ShouldBe("exec");
    }

    [Fact]
    public void every_step_proven_by_its_own_bobcat_run_is_run_evidence()
    {
        var node = gateWithRuns(null, stepRun("core", 0), stepRun("postgres", 0), stepRun("docs", 0));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("run");
        node.Detail.ShouldStartWith("all 3 steps passed in Bobcat runs");
    }

    [Fact]
    public void a_step_decided_by_a_bobcat_run_never_proves_a_commit()
    {
        // stoat#111: Bobcat stamps no commit, so a step its run decided says nothing about which tree
        // ran green, however clean the exec runs beside it were.
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 0), run("docs", 0)), stepRun("core", 0));

        node.Status.ShouldBe("done");
        node.ProvenAt.ShouldBeNull();
    }

    [Fact]
    public void a_step_still_running_in_bobcat_holds_the_gate_running()
    {
        gateWithRuns(evidence(run("core", 0), run("docs", 0)), stepRun("postgres", 0, finished: false)).Status.ShouldBe("running");
    }

    [Fact]
    public void a_step_tagged_run_never_proves_a_gate_that_declares_no_steps()
    {
        // The whole gate's tag is {plan}/{node}; a step's run is under a longer one, and LatestFor is exact.
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(
            """
            schema: 1
            plan: epic
            nodes:
              - id: suite-green
                kind: test-run-gate
            """).Document, null, Noon, []);
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation([stepRun("postgres", 0)], null, Noon));

        PlanStatus.For(plan, ObservationStores.Empty() with { Runs = observed }).Nodes.Single().Status.ShouldBe("waiting");
    }

    // ------------------------------------------------------------------- stoat#182: a gate with no steps that ran a Bobcat Gate

    private const string PlanWithoutSteps =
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

    // A Bobcat Gate under BOBCAT_RUN_TAG={plan}/{node} publishes each unit as {plan}/{node}/{project}.{framework}.
    private static BobcatRun gateUnit(string unit, int exitCode, bool finished = true, int minutesAgo = 3)
        => new(Guid.NewGuid(), unit.Split('.')[0], finished, false, finished ? exitCode : null, Noon.AddMinutes(-minutesAgo),
            $"{RunTag.For("epic", "suite-green")}/{unit}", 10, finished ? 10 : 0, null, null, null, null);

    private static NodeStatusView gateWithoutSteps(GateEvidence? evidence, params BobcatRun[] runs)
    {
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(PlanWithoutSteps).Document, null, Noon, []);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#1", "issue", "closed", "t", [], [], [], false, Noon));
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(runs, null, Noon));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = observed,
            Gates = new GateEvidenceCache(evidence is null ? [] : [evidence], Noon)
        }).Nodes.Single(x => x.Id == "suite-green");
    }

    private static GateEvidence wrappingExec(int? exitCode, int minutesAgo = 5, string? commit = "abc1234def")
        => new()
        {
            Id = GateEvidence.KeyFor("epic", "suite-green"),
            Runs = new()
            {
                [""] = new GateRun(Guid.NewGuid(), null, "./build.sh Gate", commit, false, "box", Noon.AddMinutes(-minutesAgo),
                    exitCode is null ? null : Noon, exitCode)
            }
        };

    [Fact]
    public void a_gate_with_no_steps_is_done_when_every_unit_of_its_bobcat_gate_passed()
    {
        var node = gateWithoutSteps(null, gateUnit("CoreTests.net10.0", 0), gateUnit("Http.Tests.net10.0", 0));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("run");
        node.Detail.ShouldBe("all 2 units passed in Bobcat runs");
        node.Units!.Select(x => (x.Name, x.State)).ShouldBe([("CoreTests.net10.0", "passed"), ("Http.Tests.net10.0", "passed")]);
    }

    [Fact]
    public void a_red_unit_fails_a_gate_with_no_steps_and_a_running_one_keeps_it_running()
    {
        var failed = gateWithoutSteps(null, gateUnit("CoreTests.net10.0", 0), gateUnit("Http.Tests.net10.0", 1));
        failed.Status.ShouldBe("failed");
        failed.Detail.ShouldContain("1 of 2 units failed: Http.Tests.net10.0");

        var running = gateWithoutSteps(null, gateUnit("CoreTests.net10.0", 0), gateUnit("Http.Tests.net10.0", 0, finished: false));
        running.Status.ShouldBe("running");
    }

    [Fact]
    public void a_run_under_the_exact_tag_still_decides_a_gate_with_no_steps()
    {
        var node = gateWithoutSteps(null, bareRun(exitCode: 0), gateUnit("CoreTests.net10.0", 1));

        node.Status.ShouldBe("done");
        node.Units.ShouldBeNull();
    }

    [Fact]
    public void units_from_before_the_wrapping_exec_run_never_speak_for_a_gate_with_no_steps()
    {
        var node = gateWithoutSteps(wrappingExec(exitCode: 1, minutesAgo: 2), gateUnit("CoreTests.net10.0", 0, minutesAgo: 3));

        node.Status.ShouldBe("failed");
        node.Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_red_exec_run_fails_a_gate_with_no_steps_though_every_unit_it_published_passed()
    {
        var node = gateWithoutSteps(wrappingExec(exitCode: 1), gateUnit("CoreTests.net10.0", 0));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("a unit whose host never started publishes no run");
    }

    [Fact]
    public void a_green_exec_run_wrapping_the_units_still_proves_its_commit()
    {
        var node = gateWithoutSteps(wrappingExec(exitCode: 0), gateUnit("CoreTests.net10.0", 0));

        node.Status.ShouldBe("done");
        node.ProvenAt.ShouldBe("abc1234def");
    }

    [Fact]
    public void the_no_run_hint_says_how_a_run_reaches_this_stoat()
    {
        var node = gateWithoutSteps(null);

        node.Status.ShouldBe("waiting");
        node.Detail.ShouldContain("stoat gate exec epic/suite-green -- <command>");
        node.Detail.ShouldContain("BOBCAT_MONITOR_URL");
    }

    // ------------------------------------------------------------------- stoat#153: with steps declared, the steps are the verdict

    // A run under the gate's OWN tag, {plan}/{node}: what an agent that ran the whole suite with the
    // inherited BOBCAT_RUN_TAG produces, on a gate that asked for one run per step.
    private static BobcatRun bareRun(int exitCode, bool finished = true)
        => new(Guid.NewGuid(), "MySpecs", finished, false, finished ? exitCode : null, Noon.AddMinutes(-1), RunTag.For("epic", "suite-green"),
            3, finished ? 3 : 0, null, null, null, null);

    [Fact]
    public void a_bobcat_run_under_the_bare_gate_tag_never_decides_a_gate_that_declares_steps()
    {
        // One stray un-suffixed run, green and newer than everything, while a step is red: the steps decide.
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 2)), bareRun(exitCode: 0));

        node.Status.ShouldBe("failed");
        node.Evidence.ShouldBe("exec");
        node.Detail.ShouldContain("step postgres exited 2");
        // ...and the stray run is said, so a person can see it and re-tag the next one.
        node.Detail.ShouldContain("a Bobcat run under epic/suite-green (MySpecs, passed) names no step and decides nothing");
    }

    [Fact]
    public void a_red_bare_tag_run_never_fails_a_gate_whose_steps_all_passed()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 0), run("docs", 0)), bareRun(exitCode: 1));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("exec");
        node.ProvenAt.ShouldBe("abcdef1");
        node.Detail.ShouldContain("(MySpecs, failed) names no step and decides nothing");
    }

    [Fact]
    public void a_bare_tag_run_on_a_gate_with_no_step_evidence_is_said_and_the_gate_stays_waiting()
    {
        var node = gateWithRuns(null, bareRun(exitCode: 0));

        node.Status.ShouldBe("waiting");
        node.Evidence.ShouldBeNull();
        node.RunId.ShouldBeNull();
        node.Steps!.ShouldAllBe(x => x.State == "pending");
        node.Detail.ShouldContain("a Bobcat run under epic/suite-green (MySpecs, passed) names no step and decides nothing");
        node.Detail.ShouldContain("BOBCAT_RUN_TAG=epic/suite-green/<step>");
    }

    // ------------------------------------------------------------------- stoat#153: the newest evidence decides a step

    [Fact]
    public void a_newer_gate_exec_pass_outranks_an_older_failed_bobcat_run_on_the_same_step()
    {
        // core failed its Bobcat run ten minutes ago, then was run again under stoat gate exec and passed.
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 0), run("docs", 0)), stepRun("core", exitCode: 1, minutesAgo: 10));

        node.Status.ShouldBe("done");
        node.Evidence.ShouldBe("exec");
        var core = node.Steps!.Single(x => x.Id == "core");
        core.State.ShouldBe("passed");
        core.Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_newer_gate_exec_failure_outranks_an_older_green_bobcat_run_on_the_same_step()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 3), run("docs", 0)), stepRun("postgres", exitCode: 0, minutesAgo: 10));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("step postgres exited 3");
        node.Steps!.Single(x => x.Id == "postgres").Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_bobcat_run_started_inside_a_gate_exec_wrapper_is_the_newer_of_the_two_and_decides_the_step()
    {
        // `stoat gate exec --step core -- dotnet test …` records its exec run first, then the suite it starts
        // reports to Bobcat under the step's tag seconds later: the Bobcat run is the newer, and it knows
        // which tests ran. Here the exec run started five minutes ago and the Bobcat run four.
        var node = gateWithRuns(evidence(run("core", 0), run("postgres", 0), run("docs", 0)), stepRun("core", exitCode: 1, minutesAgo: 4));

        node.Status.ShouldBe("failed");
        node.Steps!.Single(x => x.Id == "core").Evidence.ShouldBe("run");
    }

    // ------------------------------------------------------------------- stoat#225: the exec run's exit code is the command's

    [Fact]
    public void a_red_exec_run_never_passes_its_step_on_a_green_bobcat_run_it_launched()
    {
        // wv-gate on nov-5-releases: `./build.sh LocalGate` exited 255 after the sample suites it ran had all published
        // green runs under the step's tag. Here the exec run started five minutes ago and finished red at four; the green
        // Bobcat run started inside it.
        var red = run("core", 255) with { FinishedAt = Noon.AddMinutes(-1) };
        var node = gateWithRuns(evidence(red, run("postgres", 0), run("docs", 0)), stepRun("core", exitCode: 0, minutesAgo: 3));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("step core exited 255");
        var core = node.Steps!.Single(x => x.Id == "core");
        core.State.ShouldBe("failed");
        core.ExitCode.ShouldBe(255);
        core.Evidence.ShouldBe("exec");
    }

    [Fact]
    public void a_green_bobcat_run_never_passes_its_step_while_the_exec_run_that_launched_it_is_still_running()
    {
        var running = run("core", null) with { StartedAt = Noon.AddMinutes(-10) };
        var node = gateWithRuns(evidence(running, run("postgres", 0), run("docs", 0)), stepRun("core", exitCode: 0, minutesAgo: 8));

        node.Steps!.Single(x => x.Id == "core").State.ShouldBe("running");
        node.Status.ShouldBe("running");
    }

    [Fact]
    public void a_bobcat_run_started_after_a_red_exec_run_finished_is_a_new_attempt_and_decides_the_step()
    {
        // The exec run finished red at four minutes ago; the suite was run again on its own at three.
        var node = gateWithRuns(evidence(run("core", 1), run("postgres", 0), run("docs", 0)), stepRun("core", exitCode: 0, minutesAgo: 3));

        node.Steps!.Single(x => x.Id == "core").State.ShouldBe("passed");
        node.Status.ShouldBe("done");
    }

    // ------------------------------------------------------------------- stoat#167: a step that runs a Bobcat Gate

    // A Bobcat Gate under BOBCAT_RUN_TAG={plan}/{node}/{step} publishes each unit as {plan}/{node}/{step}/{project}.{framework}.
    private static BobcatRun unitRun(string step, string unit, int exitCode, bool finished = true, int minutesAgo = 3, bool orphaned = false)
        => new(Guid.NewGuid(), unit.Split('.')[0], finished, orphaned, finished ? exitCode : null, Noon.AddMinutes(-minutesAgo),
            $"{RunTag.ForStep("epic", "suite-green", step)}/{unit}", 10, finished ? 10 : 0, null, null, null, null);

    [Fact]
    public void a_step_that_ran_a_bobcat_gate_passes_when_every_unit_passed()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            unitRun("postgres", "CoreTests.net10.0", 0), unitRun("postgres", "CoreTests.net9.0", 0), unitRun("postgres", "Http.Tests.net10.0", 0));

        node.Status.ShouldBe("done");
        var postgres = node.Steps!.Single(x => x.Id == "postgres");
        postgres.State.ShouldBe("passed");
        postgres.Evidence.ShouldBe("run");
        postgres.Reason.ShouldBe("all 3 units passed");
        postgres.RunId.ShouldBeNull();
        postgres.Units!.Select(x => (x.Name, x.State)).ShouldBe(
            [("CoreTests.net10.0", "passed"), ("CoreTests.net9.0", "passed"), ("Http.Tests.net10.0", "passed")]);
    }

    [Fact]
    public void one_red_unit_fails_its_step_and_is_named()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            unitRun("postgres", "CoreTests.net10.0", 0), unitRun("postgres", "Http.Tests.net9.0", 1), unitRun("postgres", "Orphan.net10.0", 0, finished: false, orphaned: true));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("step postgres failed in Bobcat: 2 of 3 units failed: Http.Tests.net9.0, Orphan.net10.0");
        node.Steps!.Single(x => x.Id == "postgres").ExitCode.ShouldBe(1);
    }

    [Fact]
    public void a_step_is_running_while_any_unit_is_and_says_what_has_failed_so_far()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            unitRun("postgres", "CoreTests.net10.0", 1), unitRun("postgres", "Http.Tests.net10.0", 0, finished: false));

        node.Status.ShouldBe("running");
        var postgres = node.Steps!.Single(x => x.Id == "postgres");
        postgres.State.ShouldBe("running");
        postgres.Reason.ShouldBe("1 of 2 units finished, 1 failed: CoreTests.net10.0");
    }

    [Fact]
    public void a_unit_running_carries_its_own_live_count()
    {
        var running = unitRun("postgres", "Http.Tests.net10.0", 0, finished: false);
        var live = new LiveRunProgress(running.RunId, 37, 120, 4, 0, null);
        var node = gateWithLiveRuns(evidence(run("core", 0), run("docs", 0)), live, unitRun("postgres", "CoreTests.net10.0", 0), running);

        var units = node.Steps!.Single(x => x.Id == "postgres").Units!;
        units.Single(x => x.Name == "Http.Tests.net10.0").Progress.ShouldBe(live);
        units.Single(x => x.Name == "CoreTests.net10.0").Progress.ShouldBeNull();
    }

    [Fact]
    public void every_unit_finished_green_never_passes_a_step_whose_wrapping_gate_is_still_running()
    {
        // The gate starts units as workers free up: every unit started so far can be done with more to come.
        var wrapping = run("postgres", null) with { StartedAt = Noon.AddMinutes(-10), FinishedAt = null, ExitCode = null };
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0), wrapping), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 8));

        node.Steps!.Single(x => x.Id == "postgres").State.ShouldBe("running");
        node.Status.ShouldBe("running");
    }

    [Fact]
    public void a_red_gate_whose_published_units_all_passed_never_reads_green()
    {
        // A unit whose host never started publishes no run; the gate's exit code is the worst of its units.
        var wrapping = run("postgres", 2) with { StartedAt = Noon.AddMinutes(-10) };
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0), wrapping), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 8));

        node.Status.ShouldBe("failed");
        var postgres = node.Steps!.Single(x => x.Id == "postgres");
        postgres.ExitCode.ShouldBe(2);
        postgres.Reason.ShouldBe("the gate exited 2, though all 1 unit it published passed — a unit whose host never started publishes no run");
    }

    [Fact]
    public void a_unit_an_earlier_attempt_published_says_nothing_about_this_one()
    {
        // The red Http unit ran before the exec run that wraps this attempt started; this attempt published only CoreTests.
        var wrapping = run("postgres", 0) with { StartedAt = Noon.AddMinutes(-10) };
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0), wrapping),
            unitRun("postgres", "Http.Tests.net10.0", 1, minutesAgo: 30), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 8));

        node.Status.ShouldBe("done");
        node.Steps!.Single(x => x.Id == "postgres").Units!.Select(x => x.Name).ShouldBe(["CoreTests.net10.0"]);
    }

    [Fact]
    public void the_newest_run_per_unit_is_its_verdict()
    {
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            unitRun("postgres", "CoreTests.net10.0", 1, minutesAgo: 20), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 2));

        node.Steps!.Single(x => x.Id == "postgres").State.ShouldBe("passed");
    }

    [Fact]
    public void a_run_under_the_steps_own_tag_and_a_gates_units_are_two_attempts_and_the_newer_decides()
    {
        var older = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            stepRun("postgres", 1, minutesAgo: 20), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 2));
        older.Steps!.Single(x => x.Id == "postgres").State.ShouldBe("passed");

        var newer = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            stepRun("postgres", 1, minutesAgo: 2), unitRun("postgres", "CoreTests.net10.0", 0, minutesAgo: 20));
        var postgres = newer.Steps!.Single(x => x.Id == "postgres");
        postgres.State.ShouldBe("failed");
        postgres.Units.ShouldBeNull();
        postgres.RunId.ShouldNotBeNull();
    }

    [Fact]
    public void a_unit_tagged_run_never_stands_in_for_another_step()
    {
        // postgres-x is not a unit of postgres: the separator is a slash.
        var node = gateWithRuns(evidence(run("core", 0), run("docs", 0)),
            new BobcatRun(Guid.NewGuid(), "x", true, false, 0, Noon.AddMinutes(-1), "epic/suite-green/postgres-x/CoreTests.net10.0", 1, 1, null, null, null, null));

        node.Steps!.Single(x => x.Id == "postgres").State.ShouldBe("pending");
    }
}
