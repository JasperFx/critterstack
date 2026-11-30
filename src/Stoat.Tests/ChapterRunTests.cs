using Shouldly;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// The chapter runner's decisions — pure, no processes, no HTTP. Each test refuses one of the
/// wrong answers the K9DatingApp orchestrator shipped with.
/// </summary>
public class ChapterRunTests
{
    private static RunnerNode slice(string id, string status = "waiting", bool ready = true)
        => new(id, "slice", status, ready, id);

    private static RunnerDecision decide(
        IReadOnlyList<RunnerNode> nodes,
        IEnumerable<string>? running = null,
        Dictionary<string, int>? attempts = null,
        IEnumerable<string>? announced = null,
        int parallel = 2,
        int maxAttempts = 2)
        => ChapterRun.Decide(
            nodes, (running ?? []).ToHashSet(), attempts ?? [], (announced ?? []).ToHashSet(),
            new RunnerConfig(parallel, maxAttempts));

    /// <summary>
    /// The runner's actual loop, minus processes and HTTP: poll, record what was announced,
    /// record the attempt each spawn represents, poll again — feeding the decision's own output
    /// back as the next call's state, exactly as <c>RunPlanCommand</c> does. Single-shot calls
    /// cannot see a repeat-per-poll defect (#27); only replaying the loop can.
    /// </summary>
    /// <param name="busy">Nodes whose agent never exits, so the run cannot finish while they
    /// hold a slot. This is the condition the defect needed and a naive loop misses: a run that
    /// ends on the same poll as its give-up has no LATER poll to repeat it on, so the repeat
    /// only shows up while some other agent is still out there — the real run's 348 give-ups
    /// for 9 slices.</param>
    private static (List<GiveUp> GiveUps, List<SkippedNode> Skipped, int Polls) drive(
        IReadOnlyList<RunnerNode> nodes, int polls = 6, int parallel = 2, int maxAttempts = 2,
        IEnumerable<string>? busy = null)
    {
        var attempts = new Dictionary<string, int>();
        var announced = new HashSet<string>();
        var giveUps = new List<GiveUp>();
        var skipped = new List<SkippedNode>();
        var running = (busy ?? []).ToHashSet();
        var config = new RunnerConfig(parallel, maxAttempts);

        for (var poll = 0; poll < polls; poll++)
        {
            var decision = ChapterRun.Decide(nodes, running, attempts, announced, config);

            giveUps.AddRange(decision.GiveUps);
            skipped.AddRange(decision.Skipped);
            foreach (var quit in decision.GiveUps) announced.Add(quit.NodeId);
            foreach (var skip in decision.Skipped) announced.Add(skip.NodeId);

            // What the runner writes after a successful spawn — and the reason the count alone
            // can never carry once-ness: it stops here, at MaxAttempts.
            foreach (var spawn in decision.Spawn) attempts[spawn.NodeId] = spawn.Attempt;

            if (decision.Finished) return (giveUps, skipped, poll + 1);
        }

        return (giveUps, skipped, polls);
    }

    [Fact]
    public void ready_slices_spawn_up_to_the_parallel_limit_and_no_further()
    {
        var decision = decide([slice("a"), slice("b"), slice("c")], parallel: 2);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["a", "b"]);
        decision.Finished.ShouldBeFalse();
    }

    [Fact]
    public void running_agents_consume_capacity_and_their_nodes_are_never_double_spawned()
    {
        var decision = decide([slice("a"), slice("b")], running: ["a"], parallel: 2);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["b"]);
    }

    [Fact]
    public void publishes_consumes_and_prs_belong_to_other_machinery()
    {
        var decision = decide([
            new RunnerNode("ship", "publish", "waiting", true, null),
            new RunnerNode("pin", "consume", "waiting", true, null),
            new RunnerNode("the-pr", "pr", "unrealized", true, null),
            slice("a"),
        ], parallel: 4);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["a"]);
    }

    // ------------------------------------------------------------------- test-run gates (stoat#97)

    private static RunnerNode gate(string id, string status = "waiting", bool ready = true)
        => new(id, "test-run-gate", status, ready, null, Title: $"{id} green");

    // ------------------------------------------------------------------- stoat#154: a gate that names its repository

    [Fact]
    public void a_gate_naming_another_repository_is_that_checkouts_run_plan_to_launch_not_this_ones()
    {
        var decision = decideHere([gate("marten-green") with { Repo = "JasperFx/marten" }]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().Reason.ShouldBe("in JasperFx/marten, not this checkout (JasperFx/stoat) — run the loop from that repository");
    }

    [Fact]
    public void a_gate_naming_this_repository_or_none_is_launched_here()
    {
        decideHere([gate("wolverine-green") with { Repo = Here }, gate("anywhere")]).Spawn.Select(x => x.NodeId).ShouldBe(["wolverine-green", "anywhere"]);
    }

    [Fact]
    public void a_gate_naming_a_repository_is_launched_nowhere_by_a_runner_with_no_remote()
    {
        ChapterRun.Decide([gate("wolverine-green") with { Repo = "JasperFx/wolverine" }], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(),
                new RunnerConfig(2, 2, ProjectRepository: null))
            .Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void a_ready_gate_is_launched_with_no_go_ahead_like_a_slice()
    {
        // What proves a gate is fixed by the plan (a run under its tag), not by an issue's text, so it
        // needs no person's go-ahead the way an issue does.
        var decision = decide([gate("core-mode"), slice("a")]);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["core-mode", "a"]);
    }

    [Fact]
    public void a_gate_waiting_on_its_upstream_is_not_launched_early()
    {
        decide([gate("marten-outbox", ready: false)]).Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void a_running_or_done_gate_is_never_launched_again()
    {
        decide([gate("a", status: "running", ready: false), gate("b", status: "done", ready: false)])
            .Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void a_failed_gate_retries_until_the_attempt_budget_then_gives_up_once()
    {
        // A red run leaves the gate failed and ready: re-running the suite IS the work.
        var failed = gate("core-mode", status: "failed");

        var (giveUps, _, _) = drive([failed], maxAttempts: 2);

        giveUps.ShouldHaveSingleItem().NodeId.ShouldBe("core-mode");
    }

    [Fact]
    public void a_gate_attempt_succeeded_only_if_the_gate_went_done()
    {
        ChapterRun.Succeeded(gate("a", status: "done")).ShouldBeTrue();
        ChapterRun.Succeeded(gate("a", status: "failed")).ShouldBeFalse();
        ChapterRun.Succeeded(gate("a", status: "waiting")).ShouldBeFalse();
    }

    [Fact]
    public void a_red_gate_launched_past_its_dependencies_never_counts_as_a_success()
    {
        // --ignore-dependencies launches a gate while an upstream is not done (stoat#88). A red run of it is a failed attempt: only
        // waiting on the fixes of its own accepted findings (stoat#270) makes a not-done gate's attempt one that got somewhere.
        var pastItsUpstream = gate("a", status: "failed") with { DependsOn = ["upstream"], Unmet = ["upstream"] };
        ChapterRun.Succeeded(pastItsUpstream).ShouldBeFalse();

        var onItsFixes = gate("a", status: "failed") with { DependsOn = ["upstream", "a-f1"], Unmet = ["a-f1"], FixNodes = ["a-f1"] };
        ChapterRun.Succeeded(onItsFixes).ShouldBeTrue();

        var fixesDoneUpstreamNot = onItsFixes with { Unmet = ["upstream"] };
        ChapterRun.Succeeded(fixesDoneUpstreamNot).ShouldBeFalse();
    }

    // ------------------------------------------------------------------- issue nodes (stoat#68)

    private const string Here = "JasperFx/stoat";

    private static RunnerNode issue(string id, string status = "open", bool ready = true, string repo = Here,
        bool approved = true, int openPrs = 0, string? claimedBy = null)
        => new(id, "issue", status, ready, null, Repo: repo, Approved: approved, OpenPrs: openPrs, ClaimedBy: claimedBy);

    // ------------------------------------------------------------------- stoat#110: leverage first

    [Fact]
    public void with_one_slot_the_ready_node_that_unblocks_the_most_goes_first_wherever_the_plan_lists_it()
    {
        // Added mid-run, so last in the plan's order, and four gates (and everything behind them) wait on it.
        var nodes = new[]
        {
            slice("ravendb") with { Unblocks = 1 },
            slice("cosmosdb") with { Unblocks = 1 },
            slice("durability-pass-steps") with { Unblocks = 9 },
        };

        decide(nodes, parallel: 1).Spawn.Single().NodeId.ShouldBe("durability-pass-steps");
    }

    [Fact]
    public void ties_keep_the_plans_own_order()
    {
        var nodes = new[] { slice("first") with { Unblocks = 2 }, slice("second") with { Unblocks = 2 }, slice("leaf") };

        decide(nodes, parallel: 2).Spawn.Select(x => x.NodeId).ShouldBe(["first", "second"]);
    }

    // ------------------------------------------------------------------- stoat#131: a person expedites a node

    [Fact]
    public void an_expedited_node_goes_first_even_when_it_unblocks_less()
    {
        // The bobcat-1-0 case: a flaky test turning every PR red unblocked 6, against 7 for the nodes ahead of it.
        var nodes = new[]
        {
            slice("results-json") with { Unblocks = 7 },
            slice("cell-converters") with { Unblocks = 7 },
            slice("flaky-tunit-resident") with { Unblocks = 6, ExpeditedBy = "jeremy" },
        };

        decide(nodes, parallel: 1).Spawn.Single().NodeId.ShouldBe("flaky-tunit-resident");
    }

    [Fact]
    public void expedited_nodes_go_by_leverage_then_plan_order_and_the_rest_follow_by_leverage()
    {
        var nodes = new[]
        {
            slice("a") with { Unblocks = 9 },
            slice("b") with { Unblocks = 1, ExpeditedBy = "pat" },
            slice("c") with { Unblocks = 3, ExpeditedBy = "pat" },
            slice("d") with { Unblocks = 1, ExpeditedBy = "pat" },
            slice("e") with { Unblocks = 2 },
        };

        decide(nodes, parallel: 5).Spawn.Select(x => x.NodeId).ShouldBe(["c", "b", "d", "a", "e"]);
    }

    [Fact]
    public void an_expedite_never_skips_the_go_ahead()
    {
        var decision = decideHere([issue("fix", approved: false) with { ExpeditedBy = "jeremy" }]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(ChapterRun.AwaitingGoAhead);
    }

    [Fact]
    public void an_expedited_node_waits_for_a_slot_unless_the_run_reserves_one()
    {
        var nodes = new[] { slice("busy-1"), slice("busy-2"), slice("flake") with { ExpeditedBy = "jeremy" }, slice("other") };
        var running = new HashSet<string> { "busy-1", "busy-2" };

        // --parallel is the machine's cap: by default the expedited node is next, and waits.
        ChapterRun.Decide(nodes, running, new Dictionary<string, int>(), new HashSet<string>(), new RunnerConfig(2, 2))
            .Spawn.ShouldBeEmpty();

        // --expedite-slot: one slot past it, for the expedited node only.
        ChapterRun.Decide(nodes, running, new Dictionary<string, int>(), new HashSet<string>(), new RunnerConfig(2, 2, ExpediteSlot: true))
            .Spawn.Select(x => x.NodeId).ShouldBe(["flake"]);
    }

    [Fact]
    public void the_reserved_slot_is_one_never_a_second_while_one_is_over_the_cap()
    {
        var nodes = new[]
        {
            slice("busy-1"), slice("busy-2"),
            slice("first") with { ExpeditedBy = "jeremy" },
            slice("second") with { ExpeditedBy = "jeremy" },
        };
        var config = new RunnerConfig(2, 2, ExpediteSlot: true);

        ChapterRun.Decide(nodes, new HashSet<string> { "busy-1", "busy-2" }, new Dictionary<string, int>(), new HashSet<string>(), config)
            .Spawn.Select(x => x.NodeId).ShouldBe(["first"]);

        // "first" is now running in the reserved slot: three running against --parallel 2, so "second" waits.
        ChapterRun.Decide(nodes, new HashSet<string> { "busy-1", "busy-2", "first" }, new Dictionary<string, int>(), new HashSet<string>(), config)
            .Spawn.ShouldBeEmpty();
    }

    private static RunnerDecision decideHere(IReadOnlyList<RunnerNode> nodes, IEnumerable<string>? settling = null)
        => ChapterRun.Decide(nodes, new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(),
            new RunnerConfig(2, 2, Here, "stoat-runner"), (settling ?? []).ToHashSet());

    [Fact]
    public void an_approved_issue_in_this_checkouts_repository_is_launched()
    {
        decideHere([issue("fix")]).Spawn.Select(x => x.NodeId).ShouldBe(["fix"]);
    }

    [Fact]
    public void an_issue_nobody_gave_the_go_ahead_is_never_launched_and_the_wait_is_said_once()
    {
        var decision = decideHere([issue("fix", approved: false)]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(ChapterRun.AwaitingGoAhead);
        decision.Finished.ShouldBeTrue(); // nothing the loop can do: a person has to act
    }

    [Fact]
    public void an_issue_in_another_repository_is_not_this_checkouts_to_fix()
    {
        var decision = decideHere([issue("fix", repo: "JasperFx/bobcat")]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().Reason.ShouldContain("not this checkout");
    }

    [Fact]
    public void with_no_readable_remote_no_issue_is_launchable_at_all()
    {
        ChapterRun.Decide([issue("fix")], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(),
            new RunnerConfig(2, 2, ProjectRepository: null)).Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void an_issue_with_its_pr_open_is_awaiting_review_not_retried()
    {
        var decision = decideHere([issue("fix", openPrs: 1)]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.ShouldHaveSingleItem().Reason.ShouldContain("done when a person merges it");
    }

    [Fact]
    public void an_unbound_issue_has_nothing_to_fix_or_close()
    {
        decideHere([issue("fix", status: "unrealized")]).Skipped.ShouldHaveSingleItem().Reason.ShouldBe(ChapterRun.Unbound);
    }

    [Fact]
    public void a_node_someone_else_holds_is_theirs()
    {
        decideHere([issue("fix", claimedBy: "a-person")]).Spawn.ShouldBeEmpty();
        decideHere([issue("fix", claimedBy: "stoat-runner")]).Spawn.ShouldHaveSingleItem();
    }

    [Fact]
    public void an_attempt_still_settling_is_neither_retried_nor_finished()
    {
        // The agent exited and its PR is not observed yet. Retrying now would redo finished work.
        var decision = decideHere([issue("fix")], settling: ["fix"]);

        decision.Spawn.ShouldBeEmpty();
        decision.Finished.ShouldBeFalse();
    }

    [Fact]
    public void an_attempt_succeeded_if_the_evidence_moved_whatever_the_agent_said()
    {
        ChapterRun.Succeeded(slice("a", status: "done")).ShouldBeTrue();
        ChapterRun.Succeeded(slice("a", status: "failed")).ShouldBeFalse();
        ChapterRun.Succeeded(issue("fix", openPrs: 1)).ShouldBeTrue();
        ChapterRun.Succeeded(issue("fix")).ShouldBeFalse();
    }

    // ------------------------------------------------------------------- stop conditions (stoat#68)

    [Fact]
    public void the_loop_stops_starting_work_at_each_of_its_limits_and_not_before()
    {
        var limits = new LoopLimits(MaxTotalUsd: 10, MaxDuration: TimeSpan.FromMinutes(60), MaxConsecutiveFailures: 3);

        LoopStop.Reason(limits, new LoopProgress(5, TimeSpan.FromMinutes(10), 2), nextAttemptUsd: 5).ShouldBeNull();
        LoopStop.Reason(limits, new LoopProgress(6, TimeSpan.FromMinutes(10), 0), nextAttemptUsd: 5).ShouldNotBeNull().ShouldContain("total budget");
        LoopStop.Reason(limits, new LoopProgress(0, TimeSpan.FromMinutes(60), 0), null).ShouldNotBeNull().ShouldContain("--max-minutes");
        LoopStop.Reason(limits, new LoopProgress(0, TimeSpan.Zero, 3), null).ShouldNotBeNull().ShouldContain("in a row");
        LoopStop.Reason(new LoopLimits(), new LoopProgress(1000, TimeSpan.FromDays(1), 99), 100).ShouldBeNull();
    }

    [Fact]
    public void an_unready_slice_is_left_for_its_dependencies_not_spawned_early()
    {
        var decision = decide([slice("a", ready: false)]);

        decision.Spawn.ShouldBeEmpty();
        // Nothing this runner can do — that IS finished, not a hang.
        decision.Finished.ShouldBeTrue();
    }

    [Fact]
    public void an_unrealized_slice_is_skipped_with_the_reason_not_run_to_prove_nothing()
    {
        var decision = decide([slice("a", status: "unrealized")]);

        decision.Spawn.ShouldBeEmpty();
        decision.Skipped.Single().Reason.ShouldContain("bind spec identities");
        decision.Finished.ShouldBeTrue();
    }

    [Fact]
    public void a_failed_slice_retries_until_the_attempt_budget_then_gives_up()
    {
        var nodes = new[] { slice("a", status: "failed") };

        decide(nodes, attempts: new() { ["a"] = 1 }).Spawn.Single().Attempt.ShouldBe(2);

        var exhausted = decide(nodes, attempts: new() { ["a"] = 2 });
        exhausted.Spawn.ShouldBeEmpty();
        exhausted.GiveUps.Single().NodeId.ShouldBe("a");
        exhausted.Finished.ShouldBeTrue();

        // Already announced: the ledger, not the count, is what makes it once (#27).
        decide(nodes, attempts: new() { ["a"] = 2 }, announced: ["a"]).GiveUps.ShouldBeEmpty();
    }

    [Fact]
    public void a_given_up_slice_is_announced_once_across_a_whole_run_not_once_per_poll()
    {
        // ⚠️ #27, the defect this file could not see: the old test asserted attempts["a"] = 3,
        // a state the loop CANNOT produce — the runner only ever writes spawn.Attempt, which
        // stops at MaxAttempts. Driven as a loop, the node sat at the boundary and re-announced
        // on every poll: 348 give-ups for 9 slices on the first real run.
        var run = drive(
            [slice("a", status: "failed"), slice("long-runner")],
            polls: 8, maxAttempts: 1, busy: ["long-runner"]);

        // Eight polls, one give-up. Before the fix this was one per poll, forever.
        run.GiveUps.Select(x => x.NodeId).ShouldBe(["a"]);
        run.Polls.ShouldBe(8);
    }

    [Fact]
    public void an_unrealized_slice_is_announced_once_too_the_same_defect_from_the_other_side()
    {
        // Skips repeat for the same reason give-ups did — an unrealized node stays unrealized,
        // so every poll re-derives the identical answer. Once is the announcement, not the state.
        var run = drive(
            [slice("a", status: "unrealized"), slice("long-runner")],
            polls: 8, busy: ["long-runner"]);

        run.Skipped.Select(x => x.NodeId).ShouldBe(["a"]);
        run.Polls.ShouldBe(8);
    }

    [Fact]
    public void the_run_still_ends_and_still_gives_up_when_every_slice_exhausts_its_budget()
    {
        // Once-ness must not cost termination: the loop still reaches Finished, and every slice
        // that ran out of attempts is still reported exactly once.
        var run = drive([slice("a", status: "failed"), slice("b", status: "failed")], polls: 10, maxAttempts: 2);

        run.GiveUps.Select(x => x.NodeId).ShouldBe(["a", "b"]);
        run.Polls.ShouldBeLessThan(10);
    }

    [Fact]
    public void done_slices_spawn_nothing_and_an_all_done_plan_is_finished()
    {
        var decision = decide([slice("a", status: "done"), slice("b", status: "done")]);

        decision.Spawn.ShouldBeEmpty();
        decision.Finished.ShouldBeTrue();
    }

    [Fact]
    public void the_run_is_not_finished_while_an_agent_is_still_out_there()
    {
        var decision = decide([slice("a", status: "done")], running: ["b"]);

        decision.Finished.ShouldBeFalse();
    }

    // ------------------------------------------------------------------- integration branch (stoat#100)

    [Fact]
    public void a_node_waits_while_an_upstream_is_done_but_not_yet_on_the_integration_branch()
    {
        // Its worktree is cut from the integration branch: launched now, it would start without the
        // upstream's work however done the plan says that upstream is.
        var downstream = new RunnerNode("marten", "test-run-gate", "waiting", true, null, DependsOn: ["core"]);
        var config = new RunnerConfig(2, 2, Unintegrated: new HashSet<string> { "core" });

        var decision = ChapterRun.Decide([downstream], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config);

        decision.Spawn.ShouldBeEmpty();
        decision.Finished.ShouldBeTrue(); // not ready for a reason outside the loop: a person resolves the conflict
    }

    // ------------------------------------------------------------------- stoat#108: an upstream issue's merge

    private static readonly RunnerConfig InWolverine = new(1, 1, "JasperFx/wolverine");

    private static RunnerNode issueNode(string id, string status, string repo = "JasperFx/wolverine")
        => new(id, "issue", status, false, null, Repo: repo, Ref: $"{repo}#5017");

    [Fact]
    public void a_done_issue_with_a_node_still_to_build_on_it_is_one_the_integration_branch_must_carry()
    {
        var core = new RunnerNode("core-mode", "test-run-gate", "waiting", true, null, DependsOn: ["design"]);

        UpstreamIssues.ToIntegrate([issueNode("design", "done"), core], InWolverine).Single().Id.ShouldBe("design");
    }

    [Fact]
    public void an_issue_not_done_or_with_nothing_left_downstream_or_in_another_repository_is_not()
    {
        var core = new RunnerNode("core-mode", "test-run-gate", "waiting", true, null, DependsOn: ["design"]);
        var built = core with { Status = "done" };

        UpstreamIssues.ToIntegrate([issueNode("design", "pr-open"), core], InWolverine).ShouldBeEmpty();
        UpstreamIssues.ToIntegrate([issueNode("design", "done"), built], InWolverine).ShouldBeEmpty();
        // A worktree of this checkout cannot carry another repository's merge.
        UpstreamIssues.ToIntegrate([issueNode("design", "done", "JasperFx/ai-skills"), core], InWolverine).ShouldBeEmpty();
    }

    [Fact]
    public void a_node_downstream_of_a_done_issue_the_integration_branch_lacks_waits()
    {
        var core = new RunnerNode("core-mode", "test-run-gate", "waiting", true, null, DependsOn: ["design"]);
        var config = InWolverine with { Unintegrated = new HashSet<string> { "design" } };

        ChapterRun.Decide([issueNode("design", "done"), core], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config)
            .Spawn.ShouldBeEmpty();
    }

    [Fact]
    public void once_the_upstream_has_landed_the_node_is_launched()
    {
        var downstream = new RunnerNode("marten", "test-run-gate", "waiting", true, null, DependsOn: ["core"]);
        var config = new RunnerConfig(2, 2, Unintegrated: new HashSet<string>());

        ChapterRun.Decide([downstream], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config)
            .Spawn.Single().NodeId.ShouldBe("marten");
    }

    // ------------------------------------------------------------------- stoat#115: a question asked

    [Fact]
    public void a_node_whose_agent_asked_a_person_is_never_retried_until_they_answer()
    {
        var nodes = new[] { slice("pass-safety"), slice("http") };
        var config = new RunnerConfig(2, 3, AwaitingAnswer: new HashSet<string> { "pass-safety" });

        var decision = ChapterRun.Decide(nodes, new HashSet<string>(), new Dictionary<string, int> { ["pass-safety"] = 1 }, new HashSet<string>(), config);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["http"]);
        decision.Skipped.ShouldHaveSingleItem().ShouldBe(new SkippedNode("pass-safety", ChapterRun.AwaitingAnswer));
        decision.GiveUps.ShouldBeEmpty();
    }

    [Fact]
    public void a_run_holding_only_a_question_is_finished_rather_than_spinning()
    {
        var config = new RunnerConfig(2, 3, AwaitingAnswer: new HashSet<string> { "pass-safety" });

        ChapterRun.Decide([slice("pass-safety")], new HashSet<string>(), new Dictionary<string, int> { ["pass-safety"] = 1 }, new HashSet<string>(), config)
            .Finished.ShouldBeTrue();
    }

    // ------------------------------------------------------------------- stoat#101: shared resources

    private static RunnerDecision decideWith(IReadOnlyList<RunnerNode> nodes, Dictionary<string, int> resources,
        Dictionary<string, IReadOnlyList<string>> uses, IEnumerable<string>? running = null, int parallel = 4)
        => ChapterRun.Decide(nodes, (running ?? []).ToHashSet(), new Dictionary<string, int>(), new HashSet<string>(),
            new RunnerConfig(parallel, 3, Resources: resources, Uses: uses));

    [Fact]
    public void a_node_whose_resource_is_full_waits_and_says_on_what()
    {
        var decision = decideWith([slice("marten"), slice("ef-core")], new() { ["postgres"] = 1 },
            new() { ["marten"] = ["postgres"], ["ef-core"] = ["postgres"], ["running"] = ["postgres"] }, running: ["running"]);

        decision.Spawn.ShouldBeEmpty();
        decision.Waiting.ShouldNotBeNull()["marten"].ShouldBe(["postgres"]);
        decision.Waiting!["ef-core"].ShouldBe(["postgres"]);
    }

    [Fact]
    public void two_ready_nodes_on_a_resource_of_one_launch_one_at_a_time()
    {
        var decision = decideWith([slice("marten"), slice("ef-core"), slice("core")], new() { ["postgres"] = 1 },
            new() { ["marten"] = ["postgres"], ["ef-core"] = ["postgres"] });

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["marten", "core"]);
        decision.Waiting.ShouldNotBeNull().Keys.ShouldBe(["ef-core"]);
    }

    [Fact]
    public void a_node_takes_all_its_resources_or_none()
    {
        // sqlserver has room and postgres does not: it takes neither, so a node that only needs sqlserver still starts.
        var decision = decideWith([slice("both"), slice("sql-only")], new() { ["postgres"] = 1, ["sqlserver"] = 1 },
            new() { ["both"] = ["postgres", "sqlserver"], ["sql-only"] = ["sqlserver"], ["pg-runner"] = ["postgres"] }, running: ["pg-runner"]);

        decision.Spawn.Select(x => x.NodeId).ShouldBe(["sql-only"]);
        decision.Waiting.ShouldNotBeNull()["both"].ShouldBe(["postgres"]);
    }

    [Fact]
    public void a_capacity_of_two_runs_two_and_a_plan_with_no_resources_is_unchanged()
    {
        decideWith([slice("a"), slice("b")], new() { ["postgres"] = 2 }, new() { ["a"] = ["postgres"], ["b"] = ["postgres"] })
            .Spawn.Count.ShouldBe(2);
        decideWith([slice("a"), slice("b")], new(), new()).ShouldSatisfyAllConditions(
            x => x.Spawn.Count.ShouldBe(2), x => x.Waiting.ShouldBeNull());
    }
}
