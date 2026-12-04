using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A node's runs (critterstack#16): every run the console holds that is tagged for the node, one of its gate steps, a unit under
/// either, or a run tag its holder declared on a claim step, newest first, with live progress while one is in flight. And the
/// activity a run makes for its node: started, progressed, finished, and nothing for a look that saw nothing new.
/// </summary>
public class NodeRunsTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static PlanNode gate(string id, params string[] steps)
        => new() { Id = id, Kind = PlanNodeKind.TestRunGate, Title = id, DependsOn = [], Steps = steps.Select(s => new GateStep(s, null, null)).ToList() };

    private static PlanNode slice(string id) => new() { Id = id, Kind = PlanNodeKind.Slice, Title = id, DependsOn = [], Pattern = SlicePatternKind.Command };

    private static BobcatRun run(string tag, int minute, bool finished = true, int? exit = 0, bool orphaned = false)
        => new(Guid.NewGuid(), $"Suite{minute}", finished, orphaned, finished ? exit : null, Noon.AddMinutes(minute), tag, 10,
            finished ? 10 : 4, finished ? (exit == 0 ? 10 : 8) : null, finished ? (exit == 0 ? 0 : 2) : null, 0, 0);

    private static BobcatStatusCache window(params BobcatRun[] runs)
    {
        var cache = new BobcatStatusCache();
        cache.Upsert(new BobcatObservation(runs, null, Noon));
        return cache;
    }

    private static NodeClaim claimWith(params ClaimStep[] steps)
        => new() { Id = "p/core", Plan = "p", NodeId = "core", Agent = "worker", Steps = steps.ToList() };

    [Fact]
    public void a_node_lists_its_own_runs_and_its_steps_runs_and_never_another_nodes()
    {
        var own = run("p/core", 1);
        var step = run("p/core/http", 2);
        var unit = run("p/core/http/Core.Tests.net10.0", 3);
        var other = run("p/core-extras", 4);
        var otherPlan = run("q/core", 5);

        var runs = NodeRuns.For("p", gate("core", "http"), null, window(own, step, unit, other, otherPlan), new LiveRunCache());

        runs.Select(x => (x.RunId, x.Step, x.Unit)).ShouldBe([(unit.RunId, "http", "Core.Tests.net10.0"), (step.RunId, "http", null), (own.RunId, null, null)]);
        runs.ShouldAllBe(x => x.Href == $"/runs/{x.RunId}");
    }

    [Fact]
    public void a_run_tag_the_holder_declared_on_a_claim_step_speaks_for_that_step()
    {
        var declared = run("nightly/specs", 1);
        var claim = claimWith(new ClaimStep("specs", "Specs green", null, "nightly/specs", ClaimStepStates.Running, null, null, null, null));

        var runs = NodeRuns.For("p", slice("core"), claim, window(declared, run("nightly/other", 2)), new LiveRunCache());

        runs.ShouldHaveSingleItem().Step.ShouldBe("specs");
    }

    [Fact]
    public void a_run_in_flight_carries_the_consoles_live_count_and_a_finished_one_its_verdict()
    {
        var running = run("p/core", 2, finished: false);
        var failed = run("p/core", 1, exit: 1);
        var orphaned = run("p/core", 0, finished: false, orphaned: true);
        var live = new LiveRunCache([new LiveRunProgress(running.RunId, 37, 120, 3, 0, null, Passed: 35, Failed: 2)]);

        var runs = NodeRuns.For("p", slice("core"), null, window(running, failed, orphaned), live);

        runs.Select(x => x.State).ShouldBe(["running", "failed", "orphaned"]);
        runs[0].Progress.ShouldNotBeNull().Done.ShouldBe(37);
        runs[1].Progress.ShouldBeNull();
        runs[1].Failed.ShouldBe(2);
    }

    [Fact]
    public void a_node_lists_at_most_its_limit_newest_first()
    {
        var runs = Enumerable.Range(0, NodeRuns.Limit + 5).Select(i => run("p/core", i)).ToArray();

        var listed = NodeRuns.For("p", slice("core"), null, window(runs), new LiveRunCache());

        listed.Count.ShouldBe(NodeRuns.Limit);
        listed[0].RunId.ShouldBe(runs[^1].RunId);
    }

    // ------------------------------------------------------------------- activity

    private static NodeRunSighting sighting(BobcatRun run, int? done = null)
        => new("p", "core", NodeRuns.View(run, null, null,
            new LiveRunCache(done is { } d ? [new LiveRunProgress(run.RunId, d, 10, 1, 0, null)] : [])));

    [Fact]
    public void a_run_starting_progressing_and_finishing_is_activity_on_its_node()
    {
        var running = run("p/core", 1, finished: false);
        var started = NodeRunActivities.Between(new Dictionary<Guid, NodeRunSighting>(), [sighting(running, 1)], Noon);
        started.ShouldHaveSingleItem().Kind.ShouldBe(NodeRunActivityKinds.Started);
        started[0].Node.ShouldBe("core");

        var before = new Dictionary<Guid, NodeRunSighting> { [running.RunId] = sighting(running, 1) };
        NodeRunActivities.Between(before, [sighting(running, 4)], Noon).ShouldHaveSingleItem().Kind.ShouldBe(NodeRunActivityKinds.Progressed);

        var finished = running with { Finished = true, ExitCode = 0 };
        NodeRunActivities.Between(before, [sighting(finished)], Noon).ShouldHaveSingleItem().Kind.ShouldBe(NodeRunActivityKinds.Finished);
    }

    [Fact]
    public void a_look_that_saw_nothing_new_is_never_activity()
    {
        var running = run("p/core", 1, finished: false);
        var done = run("p/core", 0);
        var before = new Dictionary<Guid, NodeRunSighting> { [running.RunId] = sighting(running, 3), [done.RunId] = sighting(done) };

        NodeRunActivities.Between(before, [sighting(running, 3), sighting(done)], Noon).ShouldBeEmpty();
    }

    [Fact]
    public void a_run_first_seen_already_over_started_and_finished()
    {
        NodeRunActivities.Between(new Dictionary<Guid, NodeRunSighting>(), [sighting(run("p/core", 1))], Noon)
            .Select(x => x.Kind).ShouldBe([NodeRunActivityKinds.Started, NodeRunActivityKinds.Finished]);
    }

    [Fact]
    public void the_consoles_runs_are_sighted_on_the_active_plans_nodes_by_tag()
    {
        IReadOnlyList<PlanNode> nodes = [slice("core"), gate("gate", "http")];
        var document = new PlanDocument { Schema = 1, Plan = "p", Title = "p", Repos = new Dictionary<string, string>(), Nodes = nodes, InDependencyOrder = nodes };
        var plans = new PlanRegistry([new RegisteredPlan("p", PlanSource.Store, document, null, Noon, [])]);
        var mine = run("p/gate/http", 1, finished: false);
        var nobodys = run("elsewhere/x", 2);

        var sighted = NodeRunActivities.Sightings(plans, new ClaimSnapshot(), [(mine, null), (nobodys, null), (run("p/core", 3) with { Tag = null }, null)]);

        sighted.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            x => x.Node.ShouldBe("gate"),
            x => x.Run.Step.ShouldBe("http"));
    }

    [Fact]
    public void a_nodes_run_names_the_agent_session_that_started_it()
    {
        // critterstack#17: Bobcat stamps the session (CLAUDE_CODE_SESSION_ID) on the run, and the node's run links back to it.
        var stamped = run("p/core", 1) with { Session = "sess-7" };

        NodeRuns.For("p", slice("core"), null, window(stamped, run("p/core", 0)), new LiveRunCache())
            .Select(x => x.Session).ShouldBe(["sess-7", null]);
    }
}
