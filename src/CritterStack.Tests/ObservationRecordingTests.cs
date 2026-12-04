using Fisher;
using JasperFx.CodeGeneration.Frames;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Memories;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using Wolverine.Tracking;

namespace CritterStack.Tests;

/// <summary>
/// The OBSERVED side against the real coordination store: a poller's observation goes in as a
/// command, the recording handler appends an event only when it is news, the inline snapshot
/// folds it, and the reader hands the status derivation a snapshot that sees it.
/// </summary>
public class ObservationRecordingTests : IAsyncLifetime
{
    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("observations");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static GitHubObservation issue(string @ref, string state, string title = "t")
        => new(@ref, "issue", state, title, [], [], [], false, DateTimeOffset.UtcNow);

    // StartedAt is fixed because it IS fixed: it comes from the session file, and a sweep that saw
    // it move would be looking at a different process.
    private static readonly DateTimeOffset SessionStart = new(2026, 8, 28, 9, 0, 0, TimeSpan.Zero);

    private static AgentSessionObservation observedSession(
        string id, string state, string? cause = null, DateTimeOffset? activity = null)
        => new(id, "a session", "/code/bobcat", "/code/bobcat", "bobcat", true, "main", 100, "2.1.238", "cli",
            state, cause, SessionStart, activity ?? DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow);

    private Task<ObservationStores> snapshot() => _host.Reader.LoadAsync(TestContext.Current.CancellationToken);

    private sealed class FakeClient : IGitHubQueryClient
    {
        public required Func<string, string> Respond { get; init; }

        public Task<string> PostQueryAsync(string query, CancellationToken ct) => Task.FromResult(Respond(query));
    }

    [Fact]
    public async Task the_same_observation_twice_appends_one_event_and_a_change_appends_another()
    {
        var ct = TestContext.Current.CancellationToken;

        (await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#90", "open"), ct)).ShouldBeTrue();

        // Same facts, later timestamp: not news.
        (await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#90", "open"), ct)).ShouldBeFalse();

        (await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#90", "closed"), ct)).ShouldBeTrue();

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(GitHubIssueState.KeyFor("JasperFx/bobcat#90"), token: ct);
        events.Count.ShouldBe(2);
        events.Select(x => ((GitHubIssueObserved)x.Data).Observation.State).ShouldBe(["open", "closed"]);

        (await snapshot()).GitHub.Find("JasperFx/bobcat#90")!.State.ShouldBe("closed");
    }

    [Fact]
    public async Task bobcat_events_carry_what_changed_and_the_snapshot_still_reads_the_whole_window()
    {
        // The run window and the verdict window were appended whole on every change.
        var ct = TestContext.Current.CancellationToken;
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = DateTimeOffset.UtcNow;
        BobcatRun run(Guid id, int minutesAgo, string tag) =>
            new(id, "suite", true, false, 0, at.AddMinutes(-minutesAgo), tag, 1, 1, 1, 0, 0, 0);

        await _host.Recorder.RecordAsync(new BobcatObservation([run(a, 30, "epic/a"), run(b, 20, "epic/b")], null, at), ct);
        await _host.Recorder.RecordAsync(new BobcatObservation([run(b, 20, "epic/b"), run(c, 1, "epic/c")], null, at), ct);

        await _host.Recorder.RecordAsync(new SpecEvidenceObservation(
            [new SpecVerdict("F/one", "CleanPass", a, at.AddMinutes(-30)), new SpecVerdict("F/two", "CleanPass", a, at.AddMinutes(-30))],
            null, at), ct);
        await _host.Recorder.RecordAsync(new SpecEvidenceObservation(
            [new SpecVerdict("F/one", "CleanPass", a, at.AddMinutes(-30)), new SpecVerdict("F/two", "CleanPass", a, at.AddMinutes(-30)),
             new SpecVerdict("F/three", "Failed", c, at.AddMinutes(-1))],
            null, at), ct);

        await using var session = _host.Store.QuerySession();
        var runEvents = (await session.Events.FetchStreamAsync(BobcatRunsState.Key, token: ct))
            .Select(x => (BobcatRunsChanged)x.Data).ToList();
        runEvents.Count.ShouldBe(2);
        runEvents[1].Changed.Select(x => x.RunId).ShouldBe([c]);
        runEvents[1].Removed.ShouldBe([a]);

        var specEvents = (await session.Events.FetchStreamAsync(SpecEvidenceState.Key, token: ct))
            .Select(x => (SpecEvidenceChanged)x.Data).ToList();
        specEvents.Count.ShouldBe(2);
        specEvents[1].Changed.Select(x => x.Identity).ShouldBe(["F/three"]);

        var stores = await snapshot();
        stores.Runs.LatestFor("epic/a").ShouldBeNull();
        stores.Runs.LatestFor("epic/c")!.RunId.ShouldBe(c);
        stores.Specs.VerdictFor("F/one")!.Outcome.ShouldBe("CleanPass");
        stores.Specs.VerdictFor("F/three")!.Outcome.ShouldBe("Failed");
    }

    [Fact]
    public async Task a_baseline_is_captured_once_and_never_re_captured()
    {
        var ct = TestContext.Current.CancellationToken;

        await _host.Recorder.CaptureBaselineAsync("ship-it", "ship", "1.0.0", ct);
        await _host.Recorder.CaptureBaselineAsync("ship-it", "ship", "9.9.9", ct);

        (await snapshot()).Baselines.TryGet("ship-it", "ship").ShouldBe("1.0.0");

        // The first-ever-publish case: empty means "did not exist at capture", and it is still a capture.
        await _host.Recorder.CaptureBaselineAsync("ship-it", "brand-new", "", ct);
        await _host.Recorder.CaptureBaselineAsync("ship-it", "brand-new", "0.1.0", ct);
        (await snapshot()).Baselines.TryGet("ship-it", "brand-new").ShouldBe("");
    }

    [Fact]
    public async Task every_observation_kind_round_trips_into_the_snapshot_the_derivation_reads()
    {
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();

        await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#1", "closed"), ct);
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Fisher", ["0.9.0", "1.0.2"], null, DateTimeOffset.UtcNow), ct);
        await _host.Recorder.RecordAsync(new PackagePin("JasperFx/CritterWatch", "Fisher", "1.0.2", "Directory.Packages.props", DateTimeOffset.UtcNow), ct);
        await _host.Recorder.RecordAsync(new BobcatObservation(
            [new BobcatRun(runId, "suite", true, false, 0, DateTimeOffset.UtcNow, "epic/gate", 10, 10, 10, 0, 0, 0)],
            null, DateTimeOffset.UtcNow), ct);
        await _host.Recorder.CaptureBaselineAsync("epic", "publish", "0.9.0", ct);

        var result = PlanParser.Parse(
            """
            schema: 1
            plan: epic
            nodes:
              - id: issue
                kind: issue
                repo: JasperFx/bobcat
                issue: 1
              - id: publish
                kind: publish
                package: Fisher
                bump: major
                depends_on: [issue]
              - id: consume
                kind: consume
                repo: JasperFx/CritterWatch
                package: Fisher
                depends_on: [publish]
              - id: gate
                kind: test-run-gate
                depends_on: [consume]
            """);
        result.Errors.ShouldBeEmpty();
        var plan = new RegisteredPlan("epic", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);

        var status = PlanStatus.For(plan, await snapshot());

        status.Nodes.Single(x => x.Id == "issue").Status.ShouldBe("done");
        status.Nodes.Single(x => x.Id == "publish").Status.ShouldBe("done");
        status.Nodes.Single(x => x.Id == "consume").Status.ShouldBe("done");
        var gate = status.Nodes.Single(x => x.Id == "gate");
        gate.Status.ShouldBe("done");
        gate.RunId.ShouldBe(runId);
    }

    [Fact]
    public async Task a_poller_sweep_records_through_the_store_and_a_repeat_sweep_is_quiet()
    {
        var ct = TestContext.Current.CancellationToken;
        var plansPath = Path.Combine(Path.GetTempPath(), "critterstack-tests", $"plans_{Guid.NewGuid():N}");
        Directory.CreateDirectory(plansPath);
        File.WriteAllText(Path.Combine(plansPath, "plan.yaml"),
            """
            schema: 1
            plan: sweep
            nodes:
              - id: a
                kind: issue
                repo: JasperFx/bobcat
                issue: 90
            """);

        try
        {
            var client = new FakeClient
            {
                Respond = _ => """
                    {
                      "data": { "repository": { "i90": {
                        "__typename": "Issue", "state": "CLOSED", "title": "done thing",
                        "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                        "closedByPullRequestsReferences": { "nodes": [] }
                      } } }
                    }
                    """
            };
            var poller = new GitHubPoller(new FixedPlanReader(new PlanRegistry(plansPath)), _host.Recorder, client, NullLogger<GitHubPoller>.Instance);

            (await poller.SweepAsync(ct)).ShouldBe(1);
            (await poller.SweepAsync(ct)).ShouldBe(0);

            (await snapshot()).GitHub.Find("JasperFx/bobcat#90")!.State.ShouldBe("closed");
        }
        finally
        {
            try { Directory.Delete(plansPath, recursive: true); }
            catch { }
        }
    }

    [Fact]
    public async Task everything_survives_a_restart_because_the_store_is_the_record()
    {
        var ct = TestContext.Current.CancellationToken;

        await _host.Recorder.CaptureBaselineAsync("ship-it", "ship", "2.37.0", ct);
        await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#5", "open"), ct);
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode("ship-it/ship", "ship-it", "ship", "agent-a", TimeSpan.FromMinutes(30)), ct);

        // "Restart": a new host on the same file. A re-baseline against a later feed state would
        // wait for the NEXT bump forever; the captured one is what makes done detectable — and
        // the claim is still held, because the lease, not the process, is its lifetime.
        await _host.StopAsync();
        var restarted = await CritterStackHost.StartAsync("observations", dbPath: _host.DbPath);
        try
        {
            var snapshot = await restarted.Reader.LoadAsync(ct);
            snapshot.Baselines.TryGet("ship-it", "ship").ShouldBe("2.37.0");
            snapshot.GitHub.Find("JasperFx/bobcat#5")!.State.ShouldBe("open");
            snapshot.Claims.Find("ship-it", "ship")!.Agent.ShouldBe("agent-a");

            (await restarted.Recorder.RecordAsync(issue("JasperFx/bobcat#5", "open"), ct)).ShouldBeFalse();
        }
        finally
        {
            await restarted.DisposeAsync();
        }
    }

    /// <summary>
    /// The CritterWatch gate, kept here on purpose: <c>chain.IsTransactional</c> is NOT proof a
    /// commit exists. Below WolverineFx 6.28.2 a store-agnostic chain could compile, bind, run,
    /// and silently discard its write. So: drive every command through once (chains compile
    /// lazily), then look for the SaveChangesAsync call in each chain's generated
    /// postprocessors.
    /// </summary>
    [Fact]
    public async Task every_recording_and_claim_chain_actually_commits()
    {
        var ct = TestContext.Current.CancellationToken;

        await _host.Recorder.RecordAsync(issue("JasperFx/bobcat#7", "open"), ct);
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "X", ["1.0.0"], null, DateTimeOffset.UtcNow), ct);
        await _host.Recorder.RecordAsync(new PackagePin("o/r", "X", "1.0.0", "Directory.Packages.props", DateTimeOffset.UtcNow), ct);
        await _host.Recorder.RecordAsync(new BobcatObservation([], null, DateTimeOffset.UtcNow), ct);
        await _host.Recorder.RecordAsync(observedSession("s1", SessionStates.Running), ct);
        await _host.Recorder.CaptureBaselineAsync("p", "n", "1.0.0", ct);
        await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode("p/n", "p", "n", "a", TimeSpan.FromMinutes(1)), ct);
        await _host.Bus.InvokeAsync<ReportResult>(new ReportNode("p/n", "a", "note", TimeSpan.FromMinutes(1)), ct);
        // A claim's steps ride the claim's stream, so they need the live claim above.
        await _host.Bus.InvokeAsync<ClaimStepsResult>(new DeclareClaimSteps("p/n", "a", [new ClaimStepSpec("s", "step")]), ct);
        await _host.Bus.InvokeAsync<ClaimStepsResult>(new ReportClaimStep("p/n", "a", "s", ClaimStepStates.Done), ct);
        await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode("p/n", "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RecordMemory("m1", "t", "b", null, null, null, null, null, null, false, "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RecordMemory("m2", "t", "b", null, null, null, null, null, null, false, "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new ReviseMemory("m1", "t2", null, null, null, null, null, "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RefileMemory("m1", "plan", "p", "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new LinkMemories("m1", "m2", "explains", "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new ArchiveMemory("m1", null, "a"), ct);
        await _host.Bus.InvokeAsync<MemoryCommandResult>(new RestoreMemory("m1", "a"), ct);
        // Repository gates.
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("o/gated", null, null, "a"), ct);
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate("o/gated", "CommitGate", "./build.sh CommitGate", null, null, "a"), ct);
        await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RetractRepositoryGate("o/gated", "CommitGate", "a"), ct);
        // 's declarations — asserted, leased, and appended explicitly like claims.
        await _host.Bus.InvokeAsync<DeclarationResult>(new DeclareAgent("d1", "a", "host", null, null, null, null, "x", TimeSpan.FromMinutes(1)), ct);
        await _host.Bus.InvokeAsync<DeclarationResult>(new ReportAgentActivity("d1", "a", "y", TimeSpan.FromMinutes(1)), ct);
        await _host.Bus.InvokeAsync<DeclarationResult>(new DepartAgent("d1", "a", null), ct);

        Type[] commands =
        [
            typeof(RecordGitHubObservation), typeof(RecordPackageFeedObservation),
            typeof(RecordPackagePinObservation), typeof(RecordBobcatRunsObservation),
            typeof(RecordAgentSessionObservation),
            typeof(CapturePublishBaseline), typeof(ClaimNode), typeof(ReportNode), typeof(ReleaseNode),
            typeof(RecordMemory), typeof(ReviseMemory), typeof(RefileMemory), typeof(LinkMemories),
            typeof(ArchiveMemory), typeof(RestoreMemory),
            typeof(DeclareAgent), typeof(ReportAgentActivity), typeof(DepartAgent),
            typeof(DeclareClaimSteps), typeof(ReportClaimStep), typeof(DeclareRepositoryGate), typeof(RetractRepositoryGate)
        ];

        foreach (var command in commands)
        {
            var chain = _host.Host.GetRuntime().Handlers.ChainFor(command);
            chain.ShouldNotBeNull($"no handler chain for {command.Name}");

            chain.Postprocessors.OfType<MethodCall>()
                .Any(x => x.Method.Name == nameof(IDocumentSession.SaveChangesAsync))
                .ShouldBeTrue($"{command.Name}'s chain has no SaveChangesAsync — its write would be silently discarded");
        }
    }

    [Fact]
    public async Task a_session_transition_is_news_but_the_activity_clock_ticking_is_not()
    {
        var ct = TestContext.Current.CancellationToken;

        (await _host.Recorder.RecordAsync(observedSession("s1", SessionStates.Running), ct)).ShouldBeTrue();

        // Same state, later activity: exactly the case that would otherwise append a row every few
        // seconds for every open terminal on the box.
        (await _host.Recorder.RecordAsync(
            observedSession("s1", SessionStates.Running, activity: DateTimeOffset.UtcNow.AddMinutes(1)), ct))
            .ShouldBeFalse();

        (await _host.Recorder.RecordAsync(
            observedSession("s1", SessionStates.Stopped, StopCauses.KilledMidTurn), ct)).ShouldBeTrue();

        await using var session = _host.Store.QuerySession();
        var events = await session.Events.FetchStreamAsync(AgentSessionState.KeyFor("s1"), token: ct);
        events.Count.ShouldBe(2);

        var latest = (await snapshot()).Sessions.Find("s1")!;
        latest.State.ShouldBe(SessionStates.Stopped);
        latest.StopCause.ShouldBe(StopCauses.KilledMidTurn);
    }

    [Fact]
    public async Task a_claim_naming_a_session_survives_the_round_trip_and_reaches_the_roster()
    {
        var ct = TestContext.Current.CancellationToken;

        await _host.Recorder.RecordAsync(
            observedSession("s1", SessionStates.Stopped, StopCauses.UserInterrupted), ct);

        await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode("work/parser", "work", "parser", "agent-a", TimeSpan.FromMinutes(30), "s1"), ct);

        var stores = await snapshot();
        stores.Claims.Find("work", "parser")!.Session.ShouldBe("s1");

        var view = AgentRoster.Find(new PlanRegistry([]), stores, "s1")!;
        var held = view.Claims.ShouldHaveSingleItem();
        held.Health.ShouldBe(ClaimHealth.Orphaned);
        held.Reason.ShouldContain("stopped by a user");
    }

    [Fact]
    public async Task report_node_can_fill_in_a_session_the_claim_did_not_name()
    {
        var ct = TestContext.Current.CancellationToken;

        await _host.Bus.InvokeAsync<ClaimResult>(
            new ClaimNode("work/parser", "work", "parser", "agent-a", TimeSpan.FromMinutes(30)), ct);
        await _host.Bus.InvokeAsync<ReportResult>(
            new ReportNode("work/parser", "agent-a", "found it", TimeSpan.FromMinutes(30), "s1"), ct);

        var claim = (await snapshot()).Claims.Find("work", "parser")!;
        claim.Session.ShouldBe("s1");
        claim.Note.ShouldBe("found it");
    }
}
