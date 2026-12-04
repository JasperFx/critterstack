using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// The plan page's Activity (2026-10-15): one timeline over the plan's own stream, its nodes' claims,
/// their gate runs and the GitHub observations of their issues and PRs, so a line says which node,
/// which agent and what happened rather than only an event type. Every line says whether an agent
/// asserted it or a poll observed it.
/// </summary>
public class PlanTimelineTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private static TimelineEvent at(int minute, object data) => new(data, Noon.AddMinutes(minute));

    private static PlanNode gate(string id) => new() { Id = id, Kind = PlanNodeKind.TestRunGate, Title = id, DependsOn = [] };

    private static PlanNode issue(string id, int number)
        => new() { Id = id, Kind = PlanNodeKind.Issue, Title = id, Repo = "JasperFx/wolverine", Issue = number, DependsOn = [] };

    private static TimelineSources sources(
        IEnumerable<TimelineEvent>? plan = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? claims = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? gates = null,
        Dictionary<string, IReadOnlyList<TimelineEvent>>? gitHub = null)
        => new(plan?.ToList() ?? [], claims ?? [], gates ?? [], gitHub ?? []);

    [Fact]
    public void an_authoring_event_names_the_node_and_who()
    {
        var entries = PlanTimeline.Build(sources(plan:
        [
            at(1, new NodeAdded(gate("pass-safety"), "jeremy", Noon.AddMinutes(1))),
            at(2, new DependencyAdded("pass-safety", "inline-send", "jeremy", Noon.AddMinutes(2))),
            at(3, new NodeBound("settle", "JasperFx/wolverine", 5017, null, "claude", Noon.AddMinutes(3)))
        ]));

        entries.Select(x => (x.Node, x.Summary, x.By, x.Source)).ShouldBe(
        [
            ("settle", "bound to JasperFx/wolverine#5017", "claude", "plan"),
            ("pass-safety", "now depends on inline-send", "jeremy", "plan"),
            ("pass-safety", "added (test-run-gate)", "jeremy", "plan")
        ]);
    }

    [Fact]
    public void a_claim_says_which_agent_and_session_and_is_asserted()
    {
        var entries = PlanTimeline.Build(sources(claims: new()
        {
            ["pass-safety"] =
            [
                at(1, new NodeClaimed("p", "pass-safety", "worker", Noon.AddMinutes(1), Noon.AddMinutes(31), "sess-1")),
                at(9, new ClaimReleased("worker", Noon.AddMinutes(9)))
            ]
        }));

        var claimed = entries.Single(x => x.Summary == "claimed by worker");
        claimed.Node.ShouldBe("pass-safety");
        claimed.Session.ShouldBe("sess-1");
        claimed.Provenance.ShouldBe("asserted");
        entries.First().Summary.ShouldBe("released by worker");
    }

    [Fact]
    public void a_renewal_is_only_news_when_its_note_changed()
    {
        // report_node renews every few minutes; a line per renewal would drown everything else.
        var entries = PlanTimeline.Build(sources(claims: new()
        {
            ["docs"] =
            [
                at(1, new NodeClaimed("p", "docs", "codex", Noon.AddMinutes(1), Noon.AddMinutes(31))),
                at(2, new ClaimRenewed("codex", Noon.AddMinutes(2), Noon.AddMinutes(32), "writing the guide")),
                at(3, new ClaimRenewed("codex", Noon.AddMinutes(3), Noon.AddMinutes(33), "writing the guide")),
                at(4, new ClaimRenewed("codex", Noon.AddMinutes(4), Noon.AddMinutes(34), null))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(["codex: writing the guide", "claimed by codex"]);
    }

    [Fact]
    public void a_gate_step_says_how_it_finished_with_its_commit_and_is_observed()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test -f net9.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 1, Noon.AddMinutes(1).AddSeconds(7)))
            ]
        }));

        var finished = entries.First();
        finished.Summary.ShouldBe("step http failed (exit 1) after 7s at 48d5763");
        finished.Tone.ShouldBe("failed");
        finished.Provenance.ShouldBe("observed");
        entries.Last().Summary.ShouldBe("step http started at 48d5763");
        entries.Last().Tone.ShouldBe("running");
    }

    [Fact]
    public void a_step_that_started_and_finished_in_one_millisecond_never_reads_as_still_running()
    {
        // Ordered by time alone, a tie kept stream order and newest-first put the start on top.
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                new TimelineEvent(new GateRunStarted(run, "http", "dotnet test", null, false, "box", Noon), Noon, 41),
                new TimelineEvent(new GateRunFinished(run, 1, Noon), Noon, 42)
            ]
        }));

        entries.Select(x => x.Tone).ShouldBe(["failed", "running"]);
    }

    [Fact]
    public void a_failed_gate_step_says_why_and_how_long_the_wrapper_measured()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test -f net9.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 1, Noon.AddMinutes(2), TimeSpan.FromSeconds(7),
                    "Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.\nBuild FAILED."))
            ]
        }));

        entries.First().Summary.ShouldBe(
            "step http failed (exit 1) after 7s at 48d5763: Http.csproj : error NETSDK1005: Assets file doesn't have a target for 'net9.0'.");
    }

    [Fact]
    public void a_step_passed_under_another_command_says_so_and_that_it_does_not_count()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["pass-safety"] =
            [
                at(1, new GateRunStarted(run, "http", "dotnet test --project src/Http.Tests -f net10.0", "48d5763ac1db", false, "box", Noon.AddMinutes(1))),
                at(2, new GateRunFinished(run, 0, Noon.AddMinutes(2), TimeSpan.FromSeconds(90)))
            ]
        }) with { Steps = new Dictionary<string, IReadOnlyList<GateStep>> { ["pass-safety"] = [new("http", null, "dotnet test --project src/Http.Tests -f net9.0")] } });

        var finished = entries.First();
        finished.Summary.ShouldBe("step http passed after 1m 30s, but ran `dotnet test --project src/Http.Tests -f net10.0` "
                                  + "where the step declares `dotnet test --project src/Http.Tests -f net9.0` — it does not count");
        finished.Tone.ShouldBe("failed");
    }

    [Fact]
    public void an_agents_asserted_gate_result_is_never_drawn_as_observed()
    {
        var entries = PlanTimeline.Build(sources(gates: new()
        {
            ["docs-gate"] = [at(1, new GateResultAsserted(true, "claude", "ran it by hand", Noon.AddMinutes(1)))]
        }));

        entries.Single().Provenance.ShouldBe("asserted");
        entries.Single().Summary.ShouldBe("claude asserted it passing: ran it by hand");
    }

    [Fact]
    public void github_lines_are_the_transitions_with_a_link_not_every_sweep()
    {
        GitHubObservation seen(string state, int minute, string? checks = null, params ClosingPr[] prs)
            => new("JasperFx/wolverine#5017", "issue", state, "Decide the model", [], [], prs, false, Noon.AddMinutes(minute), checks);

        var pr = new ClosingPr(5027, "open", false, "pending");
        var entries = PlanTimeline.Build(sources(gitHub: new()
        {
            ["settle"] =
            [
                at(1, new GitHubIssueObserved(seen("open", 1))),
                at(2, new GitHubIssueObserved(seen("open", 2, null, pr))),
                at(3, new GitHubIssueObserved(seen("open", 3, null, pr with { Checks = "success" }))),
                at(4, new GitHubIssueObserved(seen("closed", 4, null, pr with { State = "closed", Merged = true, Checks = "success" })))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(
        [
            "closed",
            "PR #5027 merged",
            "PR #5027 CI success",
            "PR #5027 opened",
            "issue JasperFx/wolverine#5017 open: Decide the model"
        ]);
        entries.Single(x => x.Summary == "PR #5027 opened").Link.ShouldBe("https://github.com/JasperFx/wolverine/pull/5027");
        entries.Last().Link.ShouldBe("https://github.com/JasperFx/wolverine/issues/5017");
        entries.ShouldAllBe(x => x.Provenance == "observed" && x.Node == "settle");
    }

    [Fact]
    public void a_pr_turning_conflicting_and_a_review_decision_are_activity_lines()
    {
        // Three PRs went CONFLICTING as their siblings merged, and nothing in the run said so.
        GitHubObservation seen(int minute, params ClosingPr[] prs)
            => new("JasperFx/bobcat#560", "issue", "open", "Theory rows", [], [], prs, false, Noon.AddMinutes(minute));

        var pr = new ClosingPr(587, "open", false, "success", Mergeable: "mergeable", Base: "main");
        var entries = PlanTimeline.Build(sources(gitHub: new()
        {
            ["rows"] =
            [
                at(1, new GitHubIssueObserved(seen(1, pr))),
                at(2, new GitHubIssueObserved(seen(2, pr with { Mergeable = "conflicting" }))),
                at(3, new GitHubIssueObserved(seen(3, pr with { Mergeable = "mergeable", Review = "approved" })))
            ]
        }));

        entries.Select(x => x.Summary).ShouldBe(
        [
            "PR #587 no longer conflicts",
            "PR #587 review: approved",
            "PR #587 now conflicts with main",
            "issue JasperFx/bobcat#560 open: Theory rows"
        ], ignoreOrder: true);
        entries.Single(x => x.Summary == "PR #587 now conflicts with main").Tone.ShouldBe("failed");
    }

    [Fact]
    public void the_timeline_is_newest_first_across_every_source()
    {
        var run = Guid.NewGuid();
        var entries = PlanTimeline.Build(sources(
            plan: [at(1, new NodeAdded(gate("g"), "jeremy", Noon.AddMinutes(1)))],
            claims: new() { ["g"] = [at(2, new NodeClaimed("p", "g", "runner", Noon.AddMinutes(2), Noon.AddMinutes(32)))] },
            gates: new() { ["g"] = [at(3, new GateRunStarted(run, null, "dotnet test", null, false, "box", Noon.AddMinutes(3)))] }));

        entries.Select(x => x.Source).ShouldBe(["gate", "claim", "plan"]);
    }

    [Fact]
    public void the_nodes_to_read_are_every_node_with_its_github_ref()
    {
        PlanTimeline.NodesOf([gate("g"), issue("settle", 5017)]).ShouldBe([("g", null), ("settle", "JasperFx/wolverine#5017")]);
    }

    // ------------------------------------------------------------------- critterstack#16: steps and runs beside the claim

    [Fact]
    public void the_holders_steps_and_each_report_are_lines_on_its_node()
    {
        var entries = PlanTimeline.Build(sources(claims: new()
        {
            ["core"] =
            [
                at(1, new NodeClaimed("p", "core", "worker", Noon.AddMinutes(1), Noon.AddMinutes(31))),
                at(2, new ClaimStepsDeclared("worker", [new("build", "Build it"), new("specs", "Specs green", RunTag: "p/core")], Noon.AddMinutes(2))),
                at(3, new ClaimStepReported("worker", "build", ClaimStepStates.Done, null, 0, Noon.AddMinutes(3))),
                at(4, new ClaimStepReported("worker", "specs", ClaimStepStates.Failed, "two red", null, Noon.AddMinutes(4)))
            ]
        }));

        entries.Take(3).Select(x => (x.Summary, x.Tone, x.Provenance)).ShouldBe(
        [
            ("worker: step Specs green failed: two red", "failed", "asserted"),
            ("worker: step Build it done (exit 0)", "passed", "asserted"),
            ("worker declared 2 steps: Build it, Specs green", null, "asserted")
        ]);
    }

    private static readonly Guid RunA = Guid.Parse("00000000-0000-0000-0000-00000000000a");

    private static BobcatRun bobcat(string tag, bool finished, int? exit = null, bool orphaned = false)
        => new(RunA, "CoreTests", finished, orphaned, exit, Noon.AddMinutes(5), tag, 120,
            finished ? 120 : 0, finished ? 118 : null, finished ? 2 : null, finished ? 0 : null, finished ? 0 : null);

    private static TimelineSources withRuns(IEnumerable<TimelineEvent> runs, Dictionary<string, IReadOnlyList<TimelineEvent>>? claims = null)
        => new([], claims ?? new() { ["core"] = [], ["gate"] = [] }, new Dictionary<string, IReadOnlyList<TimelineEvent>>(), new Dictionary<string, IReadOnlyList<TimelineEvent>>(),
            new Dictionary<string, IReadOnlyList<GateStep>> { ["gate"] = [new GateStep("http", null, null)] }, "p", runs.ToList());

    private static TimelineEvent changed(int minute, params BobcatRun[] runs)
        => new(new BobcatRunsChanged(runs, [], null, Noon.AddMinutes(minute)), Noon.AddMinutes(minute), minute * 10);

    [Fact]
    public void a_run_tagged_for_a_node_starts_and_finishes_on_that_node_with_a_link_to_the_console()
    {
        var entries = PlanTimeline.Build(withRuns([changed(6, bobcat("p/core", false)), changed(9, bobcat("p/core", true, exit: 1))]));

        entries.Select(x => (x.Node, x.Source, x.Summary, x.Tone, x.Provenance)).ShouldBe(
        [
            ("core", "run", "run CoreTests failed (exit 1): 118 passed, 2 failed of 120", "failed", "observed"),
            ("core", "run", "run CoreTests started", null, "observed")
        ]);
        entries.ShouldAllBe(x => x.Run == RunA && x.Link == $"/runs/{RunA}");
        entries[1].At.ShouldBe(Noon.AddMinutes(5));
    }

    [Fact]
    public void a_steps_run_names_its_step_and_a_holders_declared_run_tag_is_its_steps()
    {
        var claims = new Dictionary<string, IReadOnlyList<TimelineEvent>>
        {
            ["core"] = [at(1, new ClaimStepsDeclared("worker", [new("specs", "Specs", RunTag: "nightly/specs")], Noon.AddMinutes(1)))],
            ["gate"] = []
        };

        var gateRun = bobcat("p/gate/http", true, exit: 0);
        var declared = bobcat("nightly/specs", true, exit: 0) with { RunId = Guid.NewGuid() };
        var entries = PlanTimeline.Build(withRuns([changed(6, gateRun, declared)], claims)).Where(x => x.Source == "run").ToList();

        entries.Where(x => x.Node == "gate").Select(x => x.Summary).ShouldContain("run CoreTests (step http) passed: 118 passed, 2 failed of 120");
        entries.Where(x => x.Node == "core").Select(x => x.Summary).ShouldContain("run CoreTests (step specs) started");
    }

    [Fact]
    public void a_run_another_plan_tagged_is_never_a_line_here_and_a_compacted_window_says_nothing_new()
    {
        var compacted = new TimelineEvent(new JasperFx.Events.Compacted<BobcatRunsState>(
            new BobcatRunsState { Latest = new BobcatObservation([bobcat("p/core", true, exit: 0)], null, Noon) }, Guid.Empty, BobcatRunsState.Key), Noon, 1);
        var elsewhere = bobcat("q/core", false) with { RunId = Guid.NewGuid() };

        PlanTimeline.Build(withRuns([compacted, changed(6, elsewhere)])).ShouldBeEmpty();
    }

    [Fact]
    public void a_run_line_names_the_session_that_started_the_run()
    {
        var entries = PlanTimeline.Build(withRuns([changed(6, bobcat("p/core", false) with { Session = "sess-7" })]));

        entries.ShouldHaveSingleItem().Session.ShouldBe("sess-7");
    }
}
