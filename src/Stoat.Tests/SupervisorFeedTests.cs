using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.NuGet;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Supervisor;

namespace Stoat.Tests;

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

    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("supervisor_feed");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private async Task seed()
        => (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan(Plan, Document, "seed"), ct)).Succeeded.ShouldBeTrue();

    private Task observeIssue(int number, string state, params ClosingPr[] prs)
        => _host.Recorder.RecordAsync(new GitHubObservation($"JasperFx/bobcat#{number}", "issue", state, $"issue {number}", [], [], prs, false,
            DateTimeOffset.UtcNow), ct);

    private SupervisorFeed feed(GitHubSweepHealth? health = null, CheckCountsCache? counts = null)
        => new(_host.Events, _host.Plans, _host.Reader, _host.Store, _host.Signal, NullLogger<SupervisorFeed>.Instance, health, counts);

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
        var goAhead = appeared.Single(x => x.Kind == SupervisorKinds.NeedAppeared && x.Need == NodeNeeds.GoAhead);
        goAhead.Type.ShouldBe(SupervisorTypes.Need);
        goAhead.Actor.ShouldBe(NeedActors.Person);
        goAhead.Repository.ShouldBe("JasperFx/bobcat");
        goAhead.Nodes.ShouldBe([new SupervisorNode(Plan, "fix", "open")]);
        // The dependent waits on fix, so it owes nothing yet.
        appeared.ShouldNotContain(x => x.Type == SupervisorTypes.Need && x.Nodes.Any(n => n.Node == "after"));

        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ApproveNodeForAgents(Plan, "fix", "jeremy"), ct)).Succeeded.ShouldBeTrue();
        var approved = await _host.Feed.PassAsync(ct);
        approved.ShouldContain(x => x.Kind == SupervisorKinds.NeedCleared && x.Need == NodeNeeds.GoAhead && x.Nodes.Single().Node == "fix");
        var claim = approved.Single(x => x.Kind == SupervisorKinds.NeedAppeared && x.Need == "claim");
        claim.Actor.ShouldBe(NeedActors.Agent);
        claim.Nodes.Single().Node.ShouldBe("fix");

        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode($"{Plan}/fix", Plan, "fix", "worker", TimeSpan.FromMinutes(30)), ct))
            .Succeeded.ShouldBeTrue();
        var claimed = await _host.Feed.PassAsync(ct);
        claimed.ShouldContain(x => x.Kind == SupervisorKinds.NeedCleared && x.Need == "claim");
        claimed.ShouldContain(x => x.Kind == SupervisorKinds.NodeClaimed && x.By == "worker" && x.Nodes.Single().Node == "fix");

        // The needs open now are what a client starting fresh is given.
        var snapshot = (await _host.Events.ReadAsync(null, 100, ct)).Events.Single();
        snapshot.Snapshot!.ShouldNotContain(x => x.Need == NodeNeeds.GoAhead && x.Nodes.Single().Node == "fix");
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
        pushed.Select(x => x.Kind).ShouldBe([SupervisorKinds.PrPushed, SupervisorKinds.ChecksPassed], ignoreOrder: true);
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
        _host = await StoatHost.StartAsync("supervisor_feed", dbPath: dbPath);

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
}
