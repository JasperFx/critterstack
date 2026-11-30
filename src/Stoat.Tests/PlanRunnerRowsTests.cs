using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>stoat#198: one row per repository a plan touches, and every row says why nothing is happening.</summary>
public class PlanRunnerRowsTests : IAsyncDisposable
{
    private const string Document =
        """
        schema: 1
        plan: release
        repos:
          wolverine: JasperFx/wolverine
          polecat: JasperFx/polecat
          fisher: JasperFx/fisher
        nodes:
          - id: w1
            kind: issue
            repo: wolverine
            issue: 1
          - id: p1
            kind: issue
            repo: polecat
            issue: 2
          - id: f1
            kind: issue
            repo: fisher
            issue: 3
            depends_on: [w1]
        """;

    private readonly PlanRunnerRegistry _runners = new(TimeProvider.System, gone: _ => false);

    private static PlanRunnerRegistration registration(string id, string repository, string dir, bool paused = false)
        => new(id, "release", dir, repository, "box", 4242, paused);

    private PlanStatusView status(params string[] approved)
    {
        var plan = new RegisteredPlan("release", PlanSource.Store, PlanParser.Parse(Document).Document! with
        {
            AgentApprovals = approved.ToDictionary(x => x, _ => new Stoat.Coordination.Plans.AgentApproval("jeremy", DateTimeOffset.UtcNow))
        }, null, DateTimeOffset.UtcNow, []);

        var gitHub = new GitHubStatusCache();
        foreach (var (repo, issue) in new[] { ("wolverine", 1), ("polecat", 2), ("fisher", 3) })
            gitHub.Upsert(new GitHubObservation($"JasperFx/{repo}#{issue}", "issue", "open", "t", [], [], [], false, DateTimeOffset.UtcNow));
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([], null, DateTimeOffset.UtcNow));

        return PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Runs = runs,
            PlanRunners = new PlanRunnerStateCache(_runners.ByPlan(), _runners.AllByPlan())
        });
    }

    private readonly List<IAsyncEnumerator<PlanRunnerCommand?>> _streams = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var stream in _streams) await stream.DisposeAsync();
    }

    /// <summary>An open stream IS a live runner, so a test's runner holds one.</summary>
    private async Task connected(string id, string repository, string dir, bool paused = false)
    {
        _runners.Register(registration(id, repository, dir, paused));
        var stream = _runners.Stream(id, null, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        _streams.Add(stream);
        await stream.MoveNextAsync();
    }

    private static PlanRunnerRow row(PlanStatusView status, string repository) => status.Runners.Single(x => x.Repository == repository);

    [Fact]
    public void every_repository_gets_a_row_with_or_without_a_runner()
    {
        var rows = status("w1", "p1").Runners;

        // Upstream first (stoat#240): f1 depends on w1, so wolverine, which has a repository downstream, leads; the rest is alphabetical.
        rows.Select(x => x.Repository).ShouldBe(["JasperFx/wolverine", "JasperFx/fisher", "JasperFx/polecat"]);
    }

    [Fact]
    public void ready_work_with_no_runner_never_looks_like_nothing_to_do()
    {
        var wolverine = row(status("w1"), "JasperFx/wolverine");

        wolverine.State.ShouldBe(PlanRunnerRows.NoRunner);
        wolverine.Ready.ShouldBe(1);
    }

    [Fact]
    public async Task a_paused_runner_never_looks_like_one_with_no_approved_work()
    {
        await connected("a", "JasperFx/wolverine", "/code/wolverine", paused: true);
        await connected("b", "JasperFx/polecat", "/code/polecat");

        var plan = status("w1");

        row(plan, "JasperFx/wolverine").State.ShouldBe(PlanRunnerRows.Paused);
        row(plan, "JasperFx/polecat").State.ShouldNotBe(PlanRunnerRows.Paused);
    }

    [Fact]
    public void work_waiting_on_upstream_says_so_and_ready_work_without_a_go_ahead_says_that()
    {
        var plan = status();

        row(plan, "JasperFx/fisher").State.ShouldBe(PlanRunnerRows.NoWork);
        row(plan, "JasperFx/wolverine").State.ShouldBe(PlanRunnerRows.WaitingForGoAhead);
        row(plan, "JasperFx/wolverine").AwaitingGoAhead.ShouldBe(1);
    }

    [Fact]
    public async Task a_nodes_launch_reads_the_runner_in_its_own_repository()
    {
        // The plan's newest runner is Fisher's, and it used to tell a Polecat node to go and start one.
        await connected("polecat", "JasperFx/polecat", "/code/polecat", paused: true);
        await connected("fisher", "JasperFx/fisher", "/code/fisher");

        var node = status("p1").Nodes.Single(x => x.Id == "p1");

        node.Launch!.Reason.ShouldBe(LaunchReasons.Paused);
    }

    [Fact]
    public async Task a_second_runner_on_one_checkout_is_refused_and_a_reconnect_never_is()
    {
        _runners.Register(registration("first", "JasperFx/wolverine", "/code/wolverine"));
        await using var stream = _runners.Stream("first", null, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await stream.MoveNextAsync();

        _runners.Register(registration("second", "JasperFx/wolverine", "/code/wolverine"))!.RunnerId.ShouldBe("first");
        _runners.Register(registration("first", "JasperFx/wolverine", "/code/wolverine")).ShouldBeNull();
        _runners.Register(registration("elsewhere", "JasperFx/wolverine", "/code/wolverine-copy")).ShouldBeNull();
    }
}
