using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Sessions;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// #17 — the property the whole observe-never-own stance rests on: <b>recording the same observed
/// state twice appends nothing</b>, per source. Change detection lives in
/// <c>ObservationHandler</c>, so idempotency is a property of the store rather than of poller
/// discipline — two sweeps, a restart mid-sweep, an await tool folding its own observation, and
/// none of them can append a duplicate.
/// </summary>
/// <remarks>
/// <para>
/// In code because the payloads are nested — an issue with closing PRs, a run list, a session
/// with its sub-agents — and a Gherkin table cannot carry them. The steps are
/// <see cref="StoreSpec"/>'s: <c>GivenNoEvents</c> / <c>WhenReceived</c> / <c>ThenNoEvents</c>,
/// sending the real command through Wolverine against the booted host. Each scenario carries its
/// <c>[BobcatSlice]</c>, so it is bound as that slice's specification on the Event Model beside the
/// Program.cs overlay that declares the slice.
/// </para>
/// <para>
/// Every source gets the same three answers pinned, because each is a different wrong answer to
/// refuse: the first sighting IS news, the same state again is NOT, and a genuine change IS again.
/// A spec that only checked the second would pass against a handler that records nothing at all.
/// Where a source's "same" deliberately ignores a field — a session's ticking activity clock, a
/// verdict re-proved by a newer run — that field gets a scenario of its own.
/// </para>
/// </remarks>
[BobcatFeature("Observation"), BobcatScenario]
public class ObservationSpecs(SpecHost spec) : StoreSpec(spec)
{
    private static readonly DateTimeOffset Noon = new(2026, 9, 29, 12, 0, 0, TimeSpan.Zero);

    // ------------------------------------------------------------------- GitHub

    private static GitHubObservation issue(string state, DateTimeOffset at, params string[] labels) =>
        new("JasperFx/critterstack#17", "issue", state, "Spec the Observations and Plans domains",
            labels, Assignees: [], ClosingPrs: [new ClosingPr(70, "OPEN", Merged: false)], Draft: false, ObservedAt: at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordGitHubObservation), Domain = "Observations")]
    public async Task An_issue_observed_in_the_same_state_twice_is_recorded_once()
    {
        // Given GitHub has never been asked about JasperFx/critterstack#17
        await GivenNoEvents(typeof(GitHubIssueState), GitHubIssueState.KeyFor("JasperFx/critterstack#17"));

        // When the GitHub sweep sees it open
        await WhenReceived(new RecordGitHubObservation(issue("OPEN", Noon, "spec")));

        // Then the first sighting is news
        ThenEventIsEmitted(typeof(GitHubIssueObserved));

        // When the next sweep sees exactly the same issue a minute later
        await WhenReceived(new RecordGitHubObservation(issue("OPEN", Noon.AddMinutes(1), "spec")));

        // Then nothing is appended — the clock moving is not news
        ThenNoEvents();

        // When a later sweep sees it closed
        await WhenReceived(new RecordGitHubObservation(issue("CLOSED", Noon.AddMinutes(2), "spec")));

        // Then the change is news
        ThenEventIsEmitted(typeof(GitHubIssueObserved));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordGitHubObservation), Domain = "Observations")]
    public async Task A_relabelled_issue_is_news_even_though_its_state_did_not_move()
    {
        // Given an issue GitHub reported open and labelled 'spec'
        await GivenEvents(typeof(GitHubIssueState), GitHubIssueState.KeyFor("JasperFx/critterstack#17"),
            new GitHubIssueObserved(issue("OPEN", Noon, "spec")));

        // When the sweep sees the same open issue now also labelled 'agent:working'
        await WhenReceived(new RecordGitHubObservation(issue("OPEN", Noon.AddMinutes(1), "spec", "agent:working")));

        // Then the new label is news
        ThenEventIsEmitted(typeof(GitHubIssueObserved));
    }

    // ------------------------------------------------------------------- package feeds

    private static NuGetObservation feed(DateTimeOffset at, params string[] versions) =>
        new("nuget.org", "WolverineFx", versions, Error: null, ObservedAt: at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordPackageFeedObservation), Domain = "Observations")]
    public async Task A_feed_listing_the_same_versions_twice_is_recorded_once()
    {
        // Given the feed has never been read for WolverineFx
        await GivenNoEvents(typeof(PackageFeedState), PackageFeedState.KeyFor("nuget.org", "WolverineFx"));

        // When the feed sweep lists 6.30.1
        await WhenReceived(new RecordPackageFeedObservation(feed(Noon, "6.30.1")));

        // Then the first listing is news
        ThenEventIsEmitted(typeof(PackageFeedObserved));

        // When the next sweep lists exactly 6.30.1 again
        await WhenReceived(new RecordPackageFeedObservation(feed(Noon.AddMinutes(1), "6.30.1")));

        // Then nothing is appended
        ThenNoEvents();

        // When 6.31.0 lands on the feed
        await WhenReceived(new RecordPackageFeedObservation(feed(Noon.AddMinutes(2), "6.30.1", "6.31.0")));

        // Then the new version is news
        ThenEventIsEmitted(typeof(PackageFeedObserved));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordPackageFeedObservation), Domain = "Observations")]
    public async Task A_feed_that_starts_failing_is_news_and_failing_the_same_way_again_is_not()
    {
        // An unconfigured feed name is the wiring fault a plan must surface — so the error is part
        // of what was observed, and a repeated identical error must not grow the stream either.
        var broken = new NuGetObservation("internal", "Fisher", [], "feed 'internal' is not configured", Noon);

        // Given a feed that answered with versions
        await GivenEvents(typeof(PackageFeedState), PackageFeedState.KeyFor("internal", "Fisher"),
            new PackageFeedObserved(new NuGetObservation("internal", "Fisher", ["1.9.0"], null, Noon.AddHours(-1))));

        // When the sweep reports the feed is not configured
        await WhenReceived(new RecordPackageFeedObservation(broken));

        // Then the fault is news
        ThenEventIsEmitted(typeof(PackageFeedObserved));

        // When the next sweep reports the same fault
        await WhenReceived(new RecordPackageFeedObservation(broken with { ObservedAt = Noon.AddMinutes(1) }));

        // Then the same fault is not news
        ThenNoEvents();
    }

    // ------------------------------------------------------------------- pins

    private static PackagePin pin(string? version, DateTimeOffset at) =>
        new("JasperFx/bobcat", "WolverineFx", version, version is null ? null : "Directory.Packages.props", at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordPackagePinObservation), Domain = "Observations")]
    public async Task A_downstream_pin_read_at_the_same_version_twice_is_recorded_once()
    {
        // Given JasperFx/bobcat's WolverineFx pin has never been read
        await GivenNoEvents(typeof(PackagePinState), PackagePinState.KeyFor("JasperFx/bobcat", "WolverineFx"));

        // When the pin sweep reads 6.30.1
        await WhenReceived(new RecordPackagePinObservation(pin("6.30.1", Noon)));

        // Then the first reading is news
        ThenEventIsEmitted(typeof(PackagePinObserved));

        // When the next sweep reads 6.30.1 again
        await WhenReceived(new RecordPackagePinObservation(pin("6.30.1", Noon.AddMinutes(1))));

        // Then nothing is appended
        ThenNoEvents();

        // When the repository bumps the pin to 6.31.0
        await WhenReceived(new RecordPackagePinObservation(pin("6.31.0", Noon.AddMinutes(2))));

        // Then the bump is news
        ThenEventIsEmitted(typeof(PackagePinObserved));
    }

    // ------------------------------------------------------------------- Bobcat runs

    private static readonly Guid RunId = Guid.Parse("17171717-0000-0000-0000-000000000017");

    private static BobcatObservation runs(bool finished, DateTimeOffset at) =>
        new([new BobcatRun(RunId, "CritterStack.Specs", finished, Orphaned: false, finished ? 0 : null, Noon.AddMinutes(-5),
                "dogfood/specs", TotalScenarios: 20, ScenariosFinished: finished ? 20 : 7,
                finished ? 20 : null, finished ? 0 : null, finished ? 0 : null, finished ? 0 : null)],
            Error: null, ObservedAt: at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordBobcatRunsObservation), Domain = "Observations")]
    public async Task The_run_list_observed_unchanged_is_recorded_once()
    {
        // Given the run console has never been read
        await GivenNoEvents(typeof(BobcatRunsState), BobcatRunsState.Key);

        // When the runs sweep sees a suite in flight
        await WhenReceived(new RecordBobcatRunsObservation(runs(finished: false, Noon)));

        // Then the first sighting is news
        ThenEventIsEmitted(typeof(BobcatRunsChanged));

        // When the next sweep sees the same suite at the same point
        await WhenReceived(new RecordBobcatRunsObservation(runs(finished: false, Noon.AddSeconds(30))));

        // Then nothing is appended
        ThenNoEvents();

        // When the suite finishes green
        await WhenReceived(new RecordBobcatRunsObservation(runs(finished: true, Noon.AddMinutes(1))));

        // Then the verdict is news
        ThenEventIsEmitted(typeof(BobcatRunsChanged));
    }

    private static BobcatObservation runningAt(int scenariosFinished, DateTimeOffset at) =>
        new([new BobcatRun(RunId, "CritterStack.Specs", Finished: false, Orphaned: false, ExitCode: null, Noon.AddMinutes(-5),
                "dogfood/specs", TotalScenarios: 20, ScenariosFinished: scenariosFinished,
                Passed: scenariosFinished, Failed: 0, PassedOnRetry: 0, Indeterminate: 0)],
            Error: null, ObservedAt: at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordBobcatRunsObservation), Domain = "Observations")]
    public async Task A_running_suite_moving_through_its_scenarios_is_not_news()
    {
        // While progress counted, every batch a running suite ingested appended the whole
        // run window -- 98,035 events and 8 GB on one box. The run starting and finishing are the
        // news; how far along it is belongs in memory.

        // Given the run console has never been read
        await GivenNoEvents(typeof(BobcatRunsState), BobcatRunsState.Key);

        // When the runs sweep sees a suite start
        await WhenReceived(new RecordBobcatRunsObservation(runningAt(0, Noon)));

        // Then the first sighting is news
        ThenEventIsEmitted(typeof(BobcatRunsChanged));

        // When the next sweep sees it seven scenarios in
        await WhenReceived(new RecordBobcatRunsObservation(runningAt(7, Noon.AddSeconds(15))));

        // Then nothing is appended
        ThenNoEvents();

        // When the next sweep sees it fifteen scenarios in
        await WhenReceived(new RecordBobcatRunsObservation(runningAt(15, Noon.AddSeconds(30))));

        // Then nothing is appended
        ThenNoEvents();

        // When the suite finishes green
        await WhenReceived(new RecordBobcatRunsObservation(runs(finished: true, Noon.AddMinutes(1))));

        // Then the verdict is news
        ThenEventIsEmitted(typeof(BobcatRunsChanged));
    }

    // ------------------------------------------------------------------- spec evidence

    private static SpecEvidenceObservation evidence(DateTimeOffset at, params SpecVerdict[] verdicts) =>
        new(verdicts, Error: null, ObservedAt: at);

    private static SpecEvidenceChanged recorded(DateTimeOffset at, params SpecVerdict[] verdicts) =>
        new(verdicts, Error: null, ObservedAt: at);

    private static SpecVerdict verdict(string identity, string outcome, int minutesAgo) =>
        new(identity, outcome, Guid.NewGuid(), Noon.AddMinutes(-minutesAgo));

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordSpecEvidenceObservation), Domain = "Observations")]
    public async Task A_verdict_reproved_by_a_newer_run_is_not_news_and_a_changed_outcome_is()
    {
        // A re-run moves the RunId and FinishedAt and proves the same thing; recording it would make
        // every sweep an event. The outcome changing is exactly the news.

        // Given evidence that ClaimNode's spec passed
        await GivenEvents(typeof(SpecEvidenceState), SpecEvidenceState.Key,
            recorded(Noon.AddMinutes(-10), verdict("Node Claims/Claiming", "CleanPass", 10)));

        // When a newer run passes the same spec again
        await WhenReceived(new RecordSpecEvidenceObservation(evidence(Noon, verdict("Node Claims/Claiming", "CleanPass", 1))));

        // Then nothing is appended
        ThenNoEvents();

        // When a newer run fails it
        await WhenReceived(new RecordSpecEvidenceObservation(
            evidence(Noon.AddMinutes(1), verdict("Node Claims/Claiming", "Failed", 0))));

        // Then the failure is news
        ThenEventIsEmitted(typeof(SpecEvidenceChanged));
    }

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordSpecEvidenceObservation), Domain = "Observations")]
    public async Task Runs_scrolling_off_the_consoles_window_take_no_evidence_with_them()
    {
        // GET /api/runs is a recent-runs window. Evidence is a fact about a run that happened, so a
        // sweep that simply sees fewer runs must neither forget a verdict nor append an event.

        // Given evidence for two specs, from runs still on the console
        await GivenEvents(typeof(SpecEvidenceState), SpecEvidenceState.Key,
            recorded(Noon.AddMinutes(-10),
                verdict("Node Claims/Claiming", "CleanPass", 10),
                verdict("Node Claims/Releasing", "CleanPass", 10)));

        // When a later sweep sees only the run for one of them
        await WhenReceived(new RecordSpecEvidenceObservation(evidence(Noon, verdict("Node Claims/Claiming", "CleanPass", 10))));

        // Then nothing is appended
        ThenNoEvents();

        // And both verdicts are still held
        var state = await Document<SpecEvidenceState>(SpecEvidenceState.Key);
        string.Join(", ", state.Latest.Verdicts.Select(v => v.Identity))
            .ShouldBe("Node Claims/Claiming, Node Claims/Releasing");
    }

    // ------------------------------------------------------------------- agent sessions

    private static AgentSessionObservation session(string state, DateTimeOffset lastActivity, DateTimeOffset at) =>
        new("s-17", "agent", "/code/critterstack", "/code/critterstack", "critterstack", TreeExists: true, Branch: "main", Pid: 4242,
            Version: "2.1.0", Entrypoint: "cli", State: state, StopCause: null, StartedAt: Noon.AddHours(-1),
            LastActivityAt: lastActivity, SubAgents: [], ObservedAt: at);

    [Fact]
    [BobcatSlice(SliceType = typeof(RecordAgentSessionObservation), Domain = "Observations")]
    public async Task A_working_agents_ticking_transcript_is_not_news_but_going_idle_is()
    {
        // A running agent's transcript ticks on every tool call. If that were news the store would
        // grow a row every five seconds for every open terminal; transitions are the news.

        // Given the session sweep has never seen s-17
        await GivenNoEvents(typeof(AgentSessionState), AgentSessionState.KeyFor("s-17"));

        // When the sweep sees it running
        await WhenReceived(new RecordAgentSessionObservation(session(SessionStates.Running, Noon.AddSeconds(-2), Noon)));

        // Then the first sighting is news
        ThenEventIsEmitted(typeof(AgentSessionObserved));

        // When five seconds later it is still running, with newer transcript activity
        await WhenReceived(new RecordAgentSessionObservation(
            session(SessionStates.Running, Noon.AddSeconds(4), Noon.AddSeconds(5))));

        // Then nothing is appended
        ThenNoEvents();

        // When it goes idle
        await WhenReceived(new RecordAgentSessionObservation(
            session(SessionStates.Idle, Noon.AddSeconds(4), Noon.AddSeconds(10))));

        // Then the transition is news
        ThenEventIsEmitted(typeof(AgentSessionObserved));
    }

    // ------------------------------------------------------------------- baselines

    [Fact]
    public async Task A_publish_baseline_is_captured_once_and_a_later_feed_state_never_replaces_it()
    {
        // A baseline is a fact about when watching BEGAN. Re-capturing it against a later feed would
        // erase the very bump the publish node is watching for.

        // Given no baseline for train/ship-fisher yet
        await GivenNoEvents(typeof(PublishBaseline), PublishBaseline.KeyFor("train", "ship-fisher"));

        // When the first sweep offers 1.9.0
        await WhenReceived(new CapturePublishBaseline("train", "ship-fisher", "1.9.0"));

        // Then it is captured
        ThenEventIsEmitted(typeof(PublishBaselineCaptured));

        // When a later sweep, after the publish, offers 1.10.0
        await WhenReceived(new CapturePublishBaseline("train", "ship-fisher", "1.10.0"));

        // Then nothing is appended
        ThenNoEvents();

        // And the baseline is still 1.9.0
        (await Document<PublishBaseline>(PublishBaseline.KeyFor("train", "ship-fisher"))).BaselineVersion.ShouldBe("1.9.0");
    }
}
