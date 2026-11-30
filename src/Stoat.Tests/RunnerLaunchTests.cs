using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#176: a ready node says why the plan runner is not launching it. On 2026-10-26 a ready gate under a paused runner read
/// "waiting · no run observed" for thirty minutes while a supervising session waited for a launch that could not happen.
/// </summary>
public class RunnerLaunchTests
{
    private const string Document =
        """
        schema: 1
        plan: ui
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: run-page
            kind: issue
            repo: bobcat
            issue: 793
          - id: ui-suites-green
            kind: test-run-gate
            depends_on: [run-page]
        """;

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _time = new(new DateTimeOffset(2026, 10, 26, 14, 12, 0, TimeSpan.Zero));
    private readonly PlanRunnerRegistry _runners;

    public RunnerLaunchTests()
    {
        _runners = new PlanRunnerRegistry(_time, gone: _ => false);
    }

    private static RegisteredPlan plan()
        => new("ui", PlanSource.Store, PlanParser.Parse(Document).Document, null, DateTimeOffset.UtcNow, []);

    private ObservationStores stores(bool upstreamClosed, params NodeClaim[] claims)
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/bobcat#793", "issue", upstreamClosed ? "closed" : "open", "Run page", [], [], [], false,
            _time.GetUtcNow()));
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([], null, _time.GetUtcNow()));

        return ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            Claims = new ClaimSnapshot(claims),
            PlanRunners = new PlanRunnerStateCache(_runners.ByPlan())
        };
    }

    private NodeStatusView gate(ObservationStores observed) => PlanStatus.For(plan(), observed).Nodes.Single(x => x.Id == "ui-suites-green");

    private void register(int parallel = 2, bool paused = false)
        => _runners.Register(new PlanRunnerRegistration("ui-1", "ui", "/code/bobcat", "JasperFx/bobcat", "box", 4242, paused, null, parallel));

    /// <summary>The issue's acceptance, as the runner and the registry play it: paused, the node becomes ready, the status
    /// says it is held by the pause and names who and when, a resume clears it, and once launched it says nothing.</summary>
    [Fact]
    public void a_node_that_becomes_ready_under_a_paused_runner_says_so_and_a_resume_launches_it()
    {
        register();
        _runners.Report("ui-1", new PlanRunnerStatus("running", [], []));

        // A person pauses the runner from the plan page; the runner applies it and reports its state, as run-plan does.
        var resident = ResidentState.Starting(paused: false, _time.GetUtcNow());
        var pause = new PlanRunnerCommand(_runners.Enqueue("ui-1", PlanRunnerCommands.Pause, null, "stoat-ui")!.Value,
            PlanRunnerCommands.Pause, null, "stoat-ui", _time.GetUtcNow());
        var paused = ResidentControl.Apply(resident, pause, ["run-page", "ui-suites-green"]);
        resident = paused.State;
        resident.PausedBy.ShouldBe(new PlanRunnerPause("stoat-ui", pause.At), "the runner says who paused it, rather than leaving the registry to guess");
        _runners.Acknowledge("ui-1", paused.Ack);
        _runners.Report("ui-1", new PlanRunnerStatus("paused", [], [], Paused: resident.PausedBy));

        // Not ready yet: its upstream is open, so it says nothing about a launch.
        gate(stores(upstreamClosed: false)).Launch.ShouldBeNull();

        // The upstream closes: ready, and held by the pause, naming who and when.
        var held = stores(upstreamClosed: true);
        var view = gate(held);
        view.Ready.ShouldBeTrue();
        view.Status.ShouldBe("waiting");
        view.Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Paused);
        view.Launch.Detail.ShouldContain("stoat-ui");
        view.Launch.Detail.ShouldContain("2026-10-26 14:12Z");

        var runner = PlanStatus.For(plan(), held).Runner;
        runner.State.ShouldBe("paused");
        runner.Paused.ShouldBe(new PlanRunnerPause("stoat-ui", new DateTimeOffset(2026, 10, 26, 14, 12, 0, TimeSpan.Zero)));
        runner.Parallel.ShouldBe(2);

        // A person resumes it.
        var resume = ResidentControl.Apply(resident, new PlanRunnerCommand(Guid.NewGuid(), PlanRunnerCommands.Resume, null, "jeremy", _time.GetUtcNow()), []);
        resident = resume.State;
        resident.PausedBy.ShouldBeNull();
        _runners.Report("ui-1", new PlanRunnerStatus("running", [], [], Paused: resident.PausedBy));
        gate(stores(upstreamClosed: true)).Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Next);

        // The runner launches it: claimed and running, so there is nothing left to explain.
        _runners.Report("ui-1", new PlanRunnerStatus("running", ["ui-suites-green"], []));
        var claim = new NodeClaim
        {
            Id = NodeClaim.KeyFor("ui", "ui-suites-green"), Plan = "ui", NodeId = "ui-suites-green", Agent = "stoat-runner",
            ClaimedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
        };
        var launched = gate(stores(upstreamClosed: true, claim));
        launched.ClaimedBy.ShouldBe("stoat-runner");
        launched.Launch.ShouldBeNull();
    }

    [Fact]
    public void a_second_pause_keeps_the_first_ones_who_and_when()
    {
        var first = ResidentControl.Apply(new ResidentState(false), new PlanRunnerCommand(Guid.NewGuid(), PlanRunnerCommands.Pause, null, "stoat-ui", _time.GetUtcNow()), []).State;
        var second = ResidentControl.Apply(first, new PlanRunnerCommand(Guid.NewGuid(), PlanRunnerCommands.Pause, null, "jeremy", _time.GetUtcNow().AddMinutes(5)), []).State;
        second.PausedBy.ShouldBe(first.PausedBy);
        ResidentState.Starting(paused: true, _time.GetUtcNow()).PausedBy!.By.ShouldBe(PlanRunnerPauses.StartedPaused);
    }

    [Fact]
    public void a_ready_node_with_no_runner_says_how_to_start_one()
    {
        var view = gate(stores(upstreamClosed: true));
        view.Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.NoRunner);
        view.Launch.Detail.ShouldContain("stoat run-plan ui <checkout> --watch");
        PlanStatus.For(plan(), stores(upstreamClosed: true)).Runner.State.ShouldBe(PlanRunnerSummary.NoneState);
    }

    [Fact]
    public void a_ready_node_waits_for_a_slot_when_every_one_is_in_use()
    {
        register(parallel: 2);
        _runners.Report("ui-1", new PlanRunnerStatus("running", ["a", "b"], []));

        var view = gate(stores(upstreamClosed: true));
        view.Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Slot);
        view.Launch.Detail.ShouldContain("2/2 in use");
        PlanStatus.For(plan(), stores(upstreamClosed: true)).Runner.SlotsInUse.ShouldBe(2);
    }

    [Fact]
    public void a_runner_that_registered_paused_reports_who_paused_it_even_before_it_says_so_itself()
    {
        // A runner from before stoat#176 reports no Paused: the registry falls back to its --paused registration.
        register(paused: true);
        var view = gate(stores(upstreamClosed: true));
        view.Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Paused);
        view.Launch.Detail.ShouldContain(PlanRunnerPauses.StartedPaused);
    }

    [Fact]
    public void a_node_the_runner_gave_up_on_says_it_is_held_not_next()
    {
        register();
        _runners.Report("ui-1", new PlanRunnerStatus("running", [],
            [new PlanRunnerCallout("give-up", "ui-suites-green", "given up after 2 attempt(s), last status failed", _time.GetUtcNow())]));

        gate(stores(upstreamClosed: true)).Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.Held);
    }

    [Fact]
    public void a_gone_runner_is_no_runner()
    {
        var runners = new PlanRunnerRegistry(_time, gone: _ => true);
        runners.Register(new PlanRunnerRegistration("ui-1", "ui", "/code/bobcat", "JasperFx/bobcat", "box", 4242, false));
        var observed = stores(upstreamClosed: true) with { PlanRunners = new PlanRunnerStateCache(runners.ByPlan()) };

        var view = gate(observed);
        view.Launch.ShouldNotBeNull().Reason.ShouldBe(LaunchReasons.NoRunner);
        view.Launch.Detail.ShouldContain("gone");
    }

    [Fact]
    public async Task plan_status_and_next_ready_nodes_carry_the_same_runner_state()
    {
        register();
        _runners.Report("ui-1", new PlanRunnerStatus("paused", [], [], Paused: new PlanRunnerPause("stoat-ui", _time.GetUtcNow())));
        var plans = new FixedPlanReader(new PlanRegistry([plan()]));
        var observations = new FixedObservationReader(stores(upstreamClosed: true));
        var ct = TestContext.Current.CancellationToken;

        var status = JsonDocument.Parse(await PlanTools.PlanStatusFor(plans, observations, "ui", ct)).RootElement;
        status.GetProperty("runner").GetProperty("state").GetString().ShouldBe("paused");
        status.GetProperty("runner").GetProperty("paused").GetProperty("by").GetString().ShouldBe("stoat-ui");
        var fromStatus = status.GetProperty("nodes").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "ui-suites-green").GetProperty("launch");

        var ready = JsonDocument.Parse(await PlanTools.NextReadyNodes(plans, observations, "ui", ct)).RootElement.EnumerateArray()
            .Single(x => x.GetProperty("node").GetProperty("id").GetString() == "ui-suites-green");
        ready.GetProperty("runner").GetProperty("state").GetString().ShouldBe("paused");
        ready.GetProperty("node").GetProperty("launch").GetRawText().ShouldBe(fromStatus.GetRawText());
        fromStatus.GetProperty("reason").GetString().ShouldBe(LaunchReasons.Paused);
    }
}
