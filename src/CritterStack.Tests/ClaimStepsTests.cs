using Fisher;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// An agent's declared steps on the node it holds, and the repository gates they run,
/// against the REAL store: the decisions, the stream they leave, and the lifetime of a checklist.
/// </summary>
public class ClaimStepsHandlerTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("claim-steps");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;
    private static readonly string key = NodeClaim.KeyFor("coord", "build");

    private static readonly ClaimStepSpec[] steps =
    [
        new("repro", "Reproduce the bug"),
        new("fix", "Fix the parser"),
        new("gate", "Run CommitGate", Gate: "CommitGate"),
        new("specs", "Specs green", RunTag: "coord/build")
    ];

    private Task<ClaimResult> claim(string agent = "agent-a")
        => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(key, "coord", "build", agent, TimeSpan.FromMinutes(30)), ct);

    private Task<ClaimStepsResult> declare(string agent = "agent-a", ClaimStepSpec[]? list = null)
        => _host.Bus.InvokeAsync<ClaimStepsResult>(new DeclareClaimSteps(key, agent, list ?? steps), ct);

    private Task<ClaimStepsResult> report(string step, string state, string agent = "agent-a", int? exitCode = null)
        => _host.Bus.InvokeAsync<ClaimStepsResult>(new ReportClaimStep(key, agent, step, state, ExitCode: exitCode), ct);

    private async Task<NodeClaim> stored()
        => (await _host.Reader.LoadAsync(ct)).Claims.Find("coord", "build").ShouldNotBeNull();

    private async Task<Type[]> stream()
    {
        await using var session = _host.Store.QuerySession();
        return (await session.Events.FetchStreamAsync(key, token: ct)).Select(x => x.Data.GetType()).ToArray();
    }

    [Fact]
    public async Task the_holder_declares_its_steps_and_reports_them_through()
    {
        await claim();
        (await declare()).Appended.ShouldBeTrue();

        (await stored()).Steps.Select(s => s.State).ShouldAllBe(state => state == ClaimStepStates.Pending);

        (await report("repro", ClaimStepStates.Done)).Appended.ShouldBeTrue();
        (await report("gate", ClaimStepStates.Failed, exitCode: 1)).Appended.ShouldBeTrue();

        var claimed = await stored();
        claimed.Steps.Single(s => s.Id == "repro").State.ShouldBe(ClaimStepStates.Done);
        var gate = claimed.Steps.Single(s => s.Id == "gate");
        gate.State.ShouldBe(ClaimStepStates.Failed);
        gate.ExitCode.ShouldBe(1);
        gate.Gate.ShouldBe("CommitGate");
    }

    [Fact]
    public async Task reporting_a_step_in_the_state_it_is_already_in_records_nothing()
    {
        await claim();
        await declare();
        await report("repro", ClaimStepStates.Running);

        (await report("repro", ClaimStepStates.Running)).Appended.ShouldBeFalse();
        (await declare()).Appended.ShouldBeFalse();

        (await stream()).ShouldBe([typeof(NodeClaimed), typeof(ClaimStepsDeclared), typeof(ClaimStepReported)]);
    }

    [Fact]
    public async Task re_declaring_keeps_the_state_of_every_step_whose_id_survives()
    {
        await claim();
        await declare();
        await report("repro", ClaimStepStates.Done);

        // The agent refines its plan mid-flight: a step dropped, one added, repro kept.
        await declare(list: [new("repro", "Reproduce it"), new("docs", "Update the docs")]);

        var claimed = await stored();
        claimed.Steps.Select(s => s.Id).ShouldBe(["repro", "docs"]);
        claimed.Steps[0].State.ShouldBe(ClaimStepStates.Done);
        claimed.Steps[0].Title.ShouldBe("Reproduce it");
        claimed.Steps[1].State.ShouldBe(ClaimStepStates.Pending);
    }

    [Fact]
    public async Task only_the_holder_may_declare_or_report_steps()
    {
        (await declare()).Errors.ShouldHaveSingleItem().ShouldContain("claim_node first");

        await claim("agent-a");
        await declare("agent-a");

        (await declare("agent-b")).Errors.ShouldHaveSingleItem().ShouldContain("only the holder");
        (await report("repro", ClaimStepStates.Done, agent: "agent-b")).Errors.ShouldHaveSingleItem().ShouldContain("only the holder");
    }

    [Fact]
    public async Task a_step_that_was_never_declared_or_a_state_outside_the_vocabulary_is_refused()
    {
        await claim();
        await declare();

        (await report("nope", ClaimStepStates.Done)).Errors.ShouldHaveSingleItem().ShouldContain("declare_node_steps first");
        (await report("repro", "finished")).Errors.ShouldHaveSingleItem().ShouldContain("pending | running | done | failed | skipped");
        (await declare(list: [new("a", "A"), new("a", "Again")])).Errors.ShouldContain(e => e.Contains("more than once"));
    }

    [Fact]
    public async Task the_next_agent_to_take_a_node_never_inherits_the_last_ones_checklist()
    {
        await claim("agent-a");
        await declare("agent-a");
        await report("repro", ClaimStepStates.Done, "agent-a");
        await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(key, "agent-a"), ct);

        await claim("agent-b");

        (await stored()).Steps.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_repository_gate_is_recorded_once_replaced_by_name_and_retracted()
    {
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/CritterWatch", null, null, "a"), ct);

        Task<RepositoryCommandResult> declareGate(string command) => _host.Bus.InvokeAsync<RepositoryCommandResult>(
            new DeclareRepositoryGate("JasperFx/CritterWatch", "CommitGate", command, ["frontend type-check", "gate suites"], null, "a"), ct);

        (await declareGate("./build.sh CommitGate")).EventsAppended.ShouldBe(1);
        (await declareGate("./build.sh CommitGate")).EventsAppended.ShouldBe(0);
        (await declareGate("./build.sh CommitGate --fast")).EventsAppended.ShouldBe(1);

        var repo = (await _host.Repositories.LoadAsync(ct)).Find("JasperFx/CritterWatch").ShouldNotBeNull();
        var gate = repo.Gates.ShouldHaveSingleItem();
        gate.Command.ShouldBe("./build.sh CommitGate --fast");
        gate.Composes.ShouldBe(["frontend type-check", "gate suites"]);

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RetractRepositoryGate("JasperFx/CritterWatch", "CommitGate", "a"), ct))
            .EventsAppended.ShouldBe(1);
        (await _host.Repositories.LoadAsync(ct)).Find("JasperFx/CritterWatch")!.Gates.ShouldBeEmpty();
    }
}

/// <summary>The read side: what the roster makes of a claim's steps, and what it must not.</summary>
public class ClaimStepsDerivationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

    private static RegisteredPlan plan()
    {
        var result = PlanParser.Parse(
            """
            schema: 1
            plan: coord
            nodes:
              - id: build
                kind: issue
                repo: JasperFx/critterstack
                issue: 55
            """);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("coord", PlanSource.Store, result.Document, null, Now, []);
    }

    private static NodeClaim claim(params ClaimStep[] steps) => new()
    {
        Id = NodeClaim.KeyFor("coord", "build"), Plan = "coord", NodeId = "build", Agent = "agent-a",
        // Far ahead of BOTH clocks: the roster is handed Now, but PlanStatus.For reads the real one,
        // and a lease pinned to a fixed date expired the day that date arrived (it did, 2026-10-01).
        ClaimedAt = Now.AddMinutes(-40), ExpiresAt = Now.AddYears(5), Session = "s-1", Steps = steps.ToList()
    };

    private static ClaimStep step(string id, string state, string? runTag = null, int minutesSinceUpdate = 1) =>
        new(id, id, null, runTag, state, null, null, Now.AddMinutes(-35), Now.AddMinutes(-minutesSinceUpdate));

    private static ObservationStores stores(NodeClaim claim, params BobcatRun[] runs)
    {
        var runCache = new BobcatStatusCache();
        runCache.Upsert(new BobcatObservation(runs, null, Now));

        var session = new AgentSessionObservation("s-1", "agent", "/code/critterstack", "/code/critterstack", "critterstack", true, "main",
            42, "2.1.0", "cli", SessionStates.Running, null, Now.AddHours(-1), Now, [], Now);

        return ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim]),
            Runs = runCache,
            Sessions = new AgentSessionCache([session])
        };
    }

    private static BobcatRun run(string tag, bool finished, int? exitCode) =>
        new(Guid.NewGuid(), "CritterStack.Specs", finished, Orphaned: false, exitCode, Now.AddMinutes(-5), tag, 10,
            finished ? 10 : 3, null, null, null, null);

    [Fact]
    public void every_step_reported_done_never_makes_the_node_done()
    {
        // The rule the whole feature has to keep: "an agent saying 'built it' moves no status; green
        // specs do". The issue is still open, so the node is not done — whatever the checklist says.
        var gitHub = new CritterStack.Coordination.GitHub.GitHubStatusCache();
        gitHub.Upsert(new CritterStack.Coordination.GitHub.GitHubObservation(
            "JasperFx/critterstack#55", "issue", "OPEN", "steps", [], [], [], false, Now));
        var stored = stores(claim(step("a", ClaimStepStates.Done), step("b", ClaimStepStates.Done))) with { GitHub = gitHub };

        var node = PlanStatus.For(plan(), stored).Nodes.Single();

        // The node reads as the claimed, open issue GitHub says it is.
        node.Status.ShouldBe("claimed");
    }

    [Fact]
    public void a_steps_run_tag_is_observed_evidence_kept_apart_from_what_the_agent_says()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]),
            stores(claim(step("specs", ClaimStepStates.Running, runTag: "coord/build")), run("coord/build", finished: true, exitCode: 0)),
            Now);

        var view = roster.Sessions.Single().Claims.Single().Steps.ShouldNotBeNull().Single();
        // The agent still says "running"; the run says it passed. Both are shown, neither overwrites the other.
        view.State.ShouldBe(ClaimStepStates.Running);
        view.Evidence.ShouldNotBeNull().Verdict.ShouldBe("passed");
    }

    [Fact]
    public void a_run_tag_nothing_has_run_under_says_none_rather_than_inventing_a_verdict()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]),
            stores(claim(step("specs", ClaimStepStates.Done, runTag: "coord/build-specs"))), Now);

        roster.Sessions.Single().Claims.Single().Steps!.Single().Evidence!.Verdict.ShouldBe("none");
    }

    [Fact]
    public void the_nodes_own_tagged_run_rides_beside_its_steps()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]),
            stores(claim(step("a", ClaimStepStates.Pending)), run("coord/build", finished: true, exitCode: 1)), Now);

        roster.Sessions.Single().Claims.Single().Run.ShouldNotBeNull().Verdict.ShouldBe("failed");
    }

    [Fact]
    public void a_running_step_nobody_has_touched_for_a_whole_lease_is_stalled()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]),
            stores(claim(
                step("fresh", ClaimStepStates.Running, minutesSinceUpdate: 2),
                step("stale", ClaimStepStates.Running, minutesSinceUpdate: 31),
                step("finished", ClaimStepStates.Done, minutesSinceUpdate: 90))),
            Now);

        roster.Sessions.Single().Claims.Single().Steps!.Select(s => (s.Id, s.Stalled))
            .ShouldBe([("fresh", false), ("stale", true), ("finished", false)]);
    }
}

/// <summary>A fresh claim on a gate that declares steps starts with them as its own checklist.</summary>
public class GateStepSeedingTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: pass
            kind: test-run-gate
            steps:
              - id: core
                title: CoreTests
                run: dotnet test --project src/CoreTests
              - id: http
          - id: plain
            kind: test-run-gate
        """;

    public async ValueTask InitializeAsync()
    {
        _host = await CritterStackHost.StartAsync("step-seeding");
        (await _host.Bus.InvokeAsync<CritterStack.Coordination.Plans.PlanCommandResult>(new CritterStack.Coordination.Plans.ImportPlan("outbox", Document, "seed"), ct))
            .Succeeded.ShouldBeTrue();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private Task<ClaimResult> claim(string node, string agent = "claude")
        => _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor("outbox", node), "outbox", node, agent, TimeSpan.FromMinutes(30)), ct);

    private async Task<NodeClaim> stored(string node)
        => (await _host.Reader.LoadAsync(ct)).Claims.Find("outbox", node).ShouldNotBeNull();

    [Fact]
    public async Task a_claim_on_a_gate_with_declared_steps_starts_with_them_and_their_run_tags()
    {
        (await claim("pass")).Claim!.Steps.Select(x => x.Id).ShouldBe(["core", "http"]);

        var steps = (await stored("pass")).Steps;
        steps.Select(x => (x.Id, x.Title, x.RunTag, x.State)).ShouldBe([
            ("core", "CoreTests", "outbox/pass/core", ClaimStepStates.Pending),
            ("http", "http", "outbox/pass/http", ClaimStepStates.Pending)]);
    }

    [Fact]
    public async Task a_renewal_never_seeds_again_and_a_gate_without_steps_seeds_nothing()
    {
        await claim("pass");
        await _host.Bus.InvokeAsync<ClaimStepsResult>(new ReportClaimStep(NodeClaim.KeyFor("outbox", "pass"), "claude", "core", ClaimStepStates.Done), ct);

        await claim("pass");
        (await stored("pass")).Steps.Single(x => x.Id == "core").State.ShouldBe(ClaimStepStates.Done);

        await claim("plain");
        (await stored("plain")).Steps.ShouldBeEmpty();
    }
}
