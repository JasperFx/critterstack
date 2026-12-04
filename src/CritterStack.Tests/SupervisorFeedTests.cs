using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using System.Text.Json;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Sessions;
using CritterStack.Coordination.Supervisor;

namespace CritterStack.Tests;

/// <summary>
/// What goes on the supervisor stream (critterstack#8): every fact the plan page shows from a monitor, as an event carrying what a
/// supervisor acts on (repository, PR or package, commit or version, the plan nodes), and the needs as they appear and clear. The
/// feed derives them from the same status the page shows, and says each change once, across a restart too.
/// </summary>
public class SupervisorFeedTests : IAsyncLifetime
{
    private const string Plan = "stream";

    private const string Document = """
        schema: 1
        plan: stream
        nodes:
          - id: fix
            kind: issue
            repo: JasperFx/bobcat
            issue: 1
          - id: ship
            kind: publish
            package: Bobcat.Ui
            bump: minor
          - id: after
            kind: issue
            repo: JasperFx/bobcat
            issue: 2
            depends_on: [fix]
        """;

    private CritterStackHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await CritterStackHost.StartAsync("supervisor_feed");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task seed()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();

    private Task observeIssue(int number, string state, params ClosingPr[] prs)
        => _host.Recorder.RecordAsync(new GitHubObservation($"JasperFx/bobcat#{number}", "issue", state, $"issue {number}", [], [], prs, false,
            DateTimeOffset.UtcNow), ct);

    private SupervisorFeed feed(GitHubSweepHealth? health = null, CheckCountsCache? counts = null, SessionActivityCache? activity = null)
        => new(_host.Events, _host.Derivations, _host.Store, NullLogger<SupervisorFeed>.Instance, health, counts, activity);

    private Task<bool> session(string id)
        => _host.Recorder.RecordAsync(new AgentSessionObservation(id, id, "/code/elsewhere", "/code/elsewhere", "elsewhere", true,
            "main", 100, "2.1.314", "cli", SessionStates.Running, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [],
            DateTimeOffset.UtcNow), ct);

    [Fact]
    public async Task the_first_pass_a_store_sees_records_its_baseline_and_says_nothing()
    {
        await seed();
        await observeIssue(1, "open");

        (await _host.Feed.PassAsync(ct)).ShouldBeEmpty();
        _host.Events.LastStored.ShouldBe(0);

        // ...and the next pass, with nothing changed, says nothing either.
        (await _host.Feed.PassAsync(ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task needs_appear_and_clear()
    {
        await _host.Feed.PassAsync(ct);
        await seed();
        await observeIssue(1, "open");
        await observeIssue(2, "open");

        var appeared = await _host.Feed.PassAsync(ct);
        // A bound issue nobody holds is work for an agent: no person's word stands before it (the go-ahead went in critterstack#41).
        var claim = appeared.Single(x => x.Kind == SupervisorKinds.NeedAppeared && x.Need == "claim");
        claim.Type.ShouldBe(SupervisorTypes.Need);
        claim.Actor.ShouldBe(NeedActors.Agent);
        claim.Repository.ShouldBe("JasperFx/bobcat");
        claim.Nodes.ShouldBe([new SupervisorNode(Plan, "fix", "open")]);
        appeared.ShouldNotContain(x => x.Need == "go-ahead");
        // The dependent waits on fix, so it owes nothing yet.
        appeared.ShouldNotContain(x => x.Type == SupervisorTypes.Need && x.Nodes.Any(n => n.Node == "after"));

        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode($"{Plan}/fix", Plan, "fix", "worker", TimeSpan.FromMinutes(30)), ct))
            .Succeeded.ShouldBeTrue();
        var claimed = await _host.Feed.PassAsync(ct);
        claimed.ShouldContain(x => x.Kind == SupervisorKinds.NeedCleared && x.Need == "claim");
        claimed.ShouldContain(x => x.Kind == SupervisorKinds.NodeClaimed && x.By == "worker" && x.Nodes.Single().Node == "fix");

        // The needs open now are what a client starting fresh is given.
        var snapshot = (await _host.Events.ReadAsync(null, 100, ct)).Events.Single();
        snapshot.Snapshot!.ShouldNotContain(x => x.Need == "claim" && x.Nodes.Single().Node == "fix");
    }

    [Fact]
    public async Task a_pr_carries_its_repository_number_commit_and_nodes_from_open_to_merged()
    {
        await _host.Feed.PassAsync(ct);
        await seed();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "pending", HeadSha: "aaa1111aaa"));

        var opened = (await _host.Feed.PassAsync(ct)).Single(x => x.Kind == SupervisorKinds.PrOpened);
        opened.Source.ShouldBe("github");
        opened.Repository.ShouldBe("JasperFx/bobcat");
        opened.Pr.ShouldBe(5);
        opened.Sha.ShouldBe("aaa1111aaa");
        opened.Url.ShouldBe("https://github.com/JasperFx/bobcat/pull/5");
        opened.Nodes.Select(x => (x.Plan, x.Node)).ShouldBe([(Plan, "fix")]);

        await observeIssue(1, "open", new ClosingPr(5, "open", false, "failure", HeadSha: "aaa1111aaa"));
        var red = (await _host.Feed.PassAsync(ct)).Single(x => x.Kind == SupervisorKinds.ChecksFailed);
        (red.Repository, red.Pr, red.Sha, red.State).ShouldBe(("JasperFx/bobcat", 5, "aaa1111aaa", "failed"));
        red.Nodes.Single().Node.ShouldBe("fix");

        // A push that is already green by the next pass is a push and a pass.
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "success", HeadSha: "ccc2222ccc"));
        var pushed = await _host.Feed.PassAsync(ct);
        pushed.Where(x => x.Kind is not (SupervisorKinds.NeedAppeared or SupervisorKinds.NeedCleared)).Select(x => x.Kind)
            .ShouldBe([SupervisorKinds.PrPushed, SupervisorKinds.ChecksPassed], ignoreOrder: true);
        // Green again, the PR is ready for review: a person's merge appears (critterstack#61), and not while it was red, when the
        // node was broken on the agent side instead.
        pushed.Single(x => x.Kind == SupervisorKinds.NeedAppeared).Need.ShouldBe(NodeNeeds.Merge);
        red.ShouldNotBeNull();
        pushed.Single(x => x.Kind == SupervisorKinds.ChecksPassed).Sha.ShouldBe("ccc2222ccc");

        await observeIssue(1, "closed", new ClosingPr(5, "merged", true, "success", HeadSha: "ccc2222ccc", MergeCommit: "ddd3333ddd",
            MergedAt: DateTimeOffset.UtcNow, Base: "main"));
        var merged = await _host.Feed.PassAsync(ct);
        var merge = merged.Single(x => x.Kind == SupervisorKinds.PrMerged);
        (merge.Repository, merge.Pr, merge.Sha).ShouldBe(("JasperFx/bobcat", 5, "ddd3333ddd"));
        merged.Single(x => x.Kind == SupervisorKinds.IssueClosed).Issue.ShouldBe(1);
        var done = merged.Single(x => x.Kind == SupervisorKinds.NodeStatus && x.Nodes.Single().Node == "fix");
        (done.State, done.From).ShouldBe(("done", "pr-open"));
    }

    [Fact]
    public async Task a_version_on_its_feed_is_an_event_with_the_package_version_and_nodes()
    {
        await _host.Feed.PassAsync(ct);
        await seed();
        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat.Ui", ["1.0.0"], null, DateTimeOffset.UtcNow), ct);
        await _host.Feed.PassAsync(ct);

        await _host.Recorder.RecordAsync(new NuGetObservation("nuget.org", "Bobcat.Ui", ["1.0.0", "1.1.0"], null, DateTimeOffset.UtcNow), ct);
        var shipped = (await _host.Feed.PassAsync(ct)).Single(x => x.Kind == SupervisorKinds.PackagePublished);
        (shipped.Feed, shipped.Package, shipped.Version).ShouldBe(("nuget.org", "Bobcat.Ui", "1.1.0"));
        shipped.Nodes.Single().Node.ShouldBe("ship");
        shipped.Source.ShouldBe("feed");
    }

    [Fact]
    public async Task a_throttled_sweep_says_when_it_resets_and_when_it_reads_again()
    {
        var health = new GitHubSweepHealth();
        var feed = this.feed(health);
        await feed.PassAsync(ct);

        var resetAt = DateTimeOffset.UtcNow.AddMinutes(20);
        health.RateLimited(resetAt, DateTimeOffset.UtcNow);
        var throttled = (await feed.PassAsync(ct)).Single();
        throttled.Kind.ShouldBe(SupervisorKinds.SweepThrottled);
        throttled.Until!.Value.ToUnixTimeSeconds().ShouldBe(resetAt.ToUnixTimeSeconds());

        health.Answered();
        (await feed.PassAsync(ct)).Single().Kind.ShouldBe(SupervisorKinds.SweepResumed);
    }

    [Fact]
    public async Task the_stream_says_nothing_twice_across_a_restart()
    {
        await _host.Feed.PassAsync(ct);
        await seed();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "pending", HeadSha: "aaa1111aaa"));
        (await _host.Feed.PassAsync(ct)).ShouldNotBeEmpty();
        var last = _host.Events.LastStored;

        var dbPath = _host.DbPath;
        await _host.StopAsync();
        _host = await CritterStackHost.StartAsync("supervisor_feed", dbPath: dbPath);

        (await _host.Feed.PassAsync(ct)).ShouldBeEmpty();
        _host.Events.LastStored.ShouldBe(last);

        // What changed while it was down is said once, numbered on from the earlier run.
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "failure", HeadSha: "aaa1111aaa"));
        var red = (await _host.Feed.PassAsync(ct)).Single(x => x.Kind == SupervisorKinds.ChecksFailed);
        SupervisorCursor.TryParse(red.Id, out var at).ShouldBeTrue();
        at!.Value.Stored.ShouldBeGreaterThan(last);
    }

    [Fact]
    public async Task ci_counts_go_out_as_ephemeral_events_only_when_they_move()
    {
        var counts = new CheckCountsCache();
        var feed = this.feed(counts: counts);
        await feed.PassAsync(ct);
        await seed();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "pending", HeadSha: "aaa1111aaa"));
        await feed.PassAsync(ct);

        var stored = _host.Events.LastStored;
        counts.Record("JasperFx/bobcat#5", new CheckCounts(2, 3, 0, 5));
        var progress = feed.LookEphemeral(DateTimeOffset.UtcNow).Single();
        progress.Kind.ShouldBe(SupervisorKinds.CiProgress);
        progress.Ephemeral.ShouldBeTrue();
        progress.Counts.ShouldBe(new SupervisorCounts(2, 3, 0, 5));
        (progress.Repository, progress.Pr, progress.Sha).ShouldBe(("JasperFx/bobcat", 5, "aaa1111aaa"));
        progress.Nodes.Single().Node.ShouldBe("fix");

        feed.LookEphemeral(DateTimeOffset.UtcNow).ShouldBeEmpty();

        // Never stored, and the snapshot carries the latest.
        _host.Events.LastStored.ShouldBe(stored);
        (await _host.Events.ReadAsync(null, 100, ct)).Events.Single().Snapshot!.ShouldContain(x => x.Kind == SupervisorKinds.CiProgress && x.Pr == 5);
    }

    [Fact]
    public async Task a_ci_event_names_each_failed_check_and_how_it_ended()
    {
        // critterstack#38: a job cancelled at its time cap and a test failure both counted as "failed".
        var counts = new CheckCountsCache();
        var feed = this.feed(counts: counts);
        await feed.PassAsync(ct);
        await seed();
        await observeIssue(1, "open", new ClosingPr(5, "open", false, "failure", HeadSha: "aaa1111aaa"));
        await feed.PassAsync(ct);

        counts.Record("JasperFx/bobcat#5", new PullRequestLive(new CheckCounts(0, 3, 2, 5), ["test", "long-suite"], null,
            FailedChecks: [new FailedCheck("test", "failure"), new FailedCheck("long-suite", "cancelled")]));
        var progress = feed.LookEphemeral(DateTimeOffset.UtcNow).Single();

        progress.FailedChecks.ShouldBe([new FailedCheck("test", "failure"), new FailedCheck("long-suite", "cancelled")]);
        progress.Summary.ShouldEndWith("(failed: test (failure), long-suite (cancelled))");
        progress.ToJson().ShouldContain("\"failedChecks\":[{\"name\":\"test\",\"conclusion\":\"failure\"}");

        // The same counts with another way of ending is news.
        counts.Record("JasperFx/bobcat#5", new PullRequestLive(new CheckCounts(0, 3, 2, 5), ["test", "long-suite"], null,
            FailedChecks: [new FailedCheck("test", "failure"), new FailedCheck("long-suite", "timed_out")]));
        feed.LookEphemeral(DateTimeOffset.UtcNow).Single().FailedChecks![1].Conclusion.ShouldBe("timed_out");
        feed.LookEphemeral(DateTimeOffset.UtcNow).ShouldBeEmpty();
    }

    [Fact]
    public async Task a_run_on_a_node_is_ephemeral_activity_on_that_node()
    {
        await _host.Events.InitializeAsync(ct);
        var sink = new SupervisorRunSink(_host.Events);
        var run = new NodeRunView(Guid.NewGuid(), $"{Plan}/fix", null, null, "Bobcat.Specs", "running", null, DateTimeOffset.UtcNow, 10, 4, 4, 0,
            null, null, "/runs/x", "session-1");

        sink.Publish(new NodeRunActivity(Plan, "fix", NodeRunActivityKinds.Started, run, DateTimeOffset.UtcNow));

        var page = await _host.Events.ReadAsync(new SupervisorCursor(0, 0, _host.Events.Epoch), 100, ct);
        var started = page.Events.Single();
        (started.Kind, started.RunId, started.Tag, started.Session).ShouldBe((SupervisorKinds.RunStarted, run.RunId, $"{Plan}/fix", "session-1"));
        started.Ephemeral.ShouldBeTrue();
        started.Nodes.Single().ShouldBe(new SupervisorNode(Plan, "fix"));
        _host.Events.LastStored.ShouldBe(0);

        sink.Publish(new NodeRunActivity(Plan, "fix", NodeRunActivityKinds.Finished, run with { State = "passed" }, DateTimeOffset.UtcNow));
        (await _host.Events.ReadAsync(null, 100, ct)).Events.Single().Snapshot!.ShouldBeEmpty();
    }

    [Fact]
    public async Task a_plan_filter_passes_only_the_sessions_tied_to_the_plan()
    {
        var activity = new SessionActivityCache();
        var feed = this.feed(activity: activity);
        await feed.PassAsync(ct);
        await seed();

        // Four sessions on the machine: one claims a node of the plan, one started a run tagged for one of its nodes, one leads it,
        // and one has nothing to do with it.
        foreach (var id in new[] { "claimer", "runner", "leader", "bystander" }) await session(id);
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(NodeClaim.KeyFor(Plan, "fix"), Plan, "fix", "worker", NodeClaim.DefaultLease,
            Session: "claimer"), ct)).Succeeded.ShouldBeTrue();
        await _host.Recorder.RecordAsync(new BobcatObservation([new BobcatRun(Guid.NewGuid(), "Bobcat.Specs", false, false, null,
            DateTimeOffset.UtcNow, $"{Plan}/after", null, 2, 2, 0, 0, 0, Session: "runner")], null, DateTimeOffset.UtcNow), ct);
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new TakePlanLead(Plan, "leader", "lead"), ct)).Succeeded.ShouldBeTrue();
        await feed.PassAsync(ct);

        var cursor = (await _host.Events.ReadAsync(null, 100, ct)).Cursor;
        var now = DateTimeOffset.UtcNow;
        foreach (var id in new[] { "claimer", "runner", "leader", "bystander" }) activity.Record(id, now);
        feed.LookEphemeral(now).Select(x => x.Session).ShouldBe(["claimer", "runner", "leader", "bystander"], ignoreOrder: true);

        async Task<string[]> sessionsSeenBy(string plan)
        {
            var answer = JsonDocument.Parse(await SupervisorTools.AwaitEvents(_host.Events, cursor, timeoutSeconds: 0, plan: plan,
                cancellationToken: ct)).RootElement;
            return answer.GetProperty("events").EnumerateArray()
                .Where(x => x.GetProperty("kind").GetString() == SupervisorKinds.SessionActivity)
                .Select(x => x.GetProperty("session").GetString()!).ToArray();
        }

        // await_events(plan:) passes the three tied to the plan, and never the bystander, which used to wake a supervisor every few seconds.
        (await sessionsSeenBy(Plan)).ShouldBe(["claimer", "runner", "leader"], ignoreOrder: true);
        (await sessionsSeenBy("another-plan")).ShouldBeEmpty();

        // With no plan filter every session still comes.
        (await sessionsSeenBy("")).Length.ShouldBe(4);
    }

    [Fact]
    public async Task a_runs_progress_never_reads_as_its_own_size_when_the_size_is_not_known()
    {
        await _host.Events.InitializeAsync(ct);
        var sink = new SupervisorRunSink(_host.Events);
        var run = new NodeRunView(Guid.NewGuid(), $"{Plan}/fix", null, null, "Bobcat.Specs", "running", null, DateTimeOffset.UtcNow, null, 3, 3, 0,
            null, new CritterStack.Coordination.Gates.LiveRunProgress(Guid.NewGuid(), 3, null, 1, 0, null, Passed: 3, Failed: 0), "/runs/x", "session-1");

        sink.Publish(new NodeRunActivity(Plan, "fix", NodeRunActivityKinds.Progressed, run, DateTimeOffset.UtcNow));

        var progressed = (await _host.Events.ReadAsync(new SupervisorCursor(0, 0, _host.Events.Epoch), 100, ct)).Events.Single();
        progressed.Counts.ShouldBe(new SupervisorCounts(1, 3, 0, null));
        progressed.Summary.ShouldEndWith("3 done, size not known yet");
        progressed.Summary.ShouldNotContain("of 3");

        sink.Publish(new NodeRunActivity(Plan, "fix", NodeRunActivityKinds.Progressed,
            run with { Progress = run.Progress! with { Done = 4, Total = 10, Passed = 4 } }, DateTimeOffset.UtcNow));
        (await _host.Events.ReadAsync(new SupervisorCursor(0, 0, _host.Events.Epoch), 100, ct)).Events.Last().Summary.ShouldEndWith("4 done of 10");
    }
}
