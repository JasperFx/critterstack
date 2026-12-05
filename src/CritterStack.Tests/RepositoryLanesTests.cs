using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// The repository lanes, as a pure join. Every rule here is a place the lanes could
/// disagree with another view, or hide something, and each test is named for the answer it refuses.
/// </summary>
public class RepositoryLanesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private const string Plan =
        """
        schema: 1
        plan: train
        repos:
          critterstack: JasperFx/critterstack
          bobcat: JasperFx/bobcat
        nodes:
          - id: build
            kind: issue
            repo: critterstack
            issue: 74
          - id: polish
            kind: issue
            repo: critterstack
            depends_on: [build]
          - id: ship
            kind: publish
            package: Bobcat
            bump: minor
          - id: take
            kind: consume
            repo: critterstack
            package: Bobcat
            depends_on: [ship]
          - id: slice
            kind: slice
            pattern: view
          - id: gate
            kind: test-run-gate
        """;

    private static PlanRegistry plans()
    {
        var parsed = PlanParser.Parse(Plan);
        parsed.Errors.ShouldBeEmpty();
        return new PlanRegistry([new RegisteredPlan("train", PlanSource.Store, parsed.Document, null, Now, [])]);
    }

    private static RepositoryRegistry repositories(params RepositoryRecord[] records) => new(records);

    private static RepositoryRecord repo(string slug, params string[] publishes)
        => new() { Id = RepositoryRecord.KeyFor(slug), Slug = slug, Publishes = publishes.ToList() };

    private static AgentSessionObservation session(string id, string state, string? repository, string tree = "/code/critterstack")
        => new(id, id, tree, tree, "critterstack", true, "main", 100, "2.1", "cli", state, null, Now.AddHours(-1), Now, [], Now,
            Repository: repository);

    private static NodeClaim claim(string node, string agent, string sessionId)
        => new()
        {
            Id = NodeClaim.KeyFor("train", node), Plan = "train", NodeId = node, Agent = agent,
            ClaimedAt = Now.AddMinutes(-5), ExpiresAt = Now.AddMinutes(25), Session = sessionId,
            Steps = [new ClaimStep("specs", "Write the specs", null, null, ClaimStepStates.Done, null, null, Now.AddMinutes(-4), Now.AddMinutes(-3))]
        };

    private static ObservationStores stores(IEnumerable<AgentSessionObservation>? sessions = null, IEnumerable<NodeClaim>? claims = null)
        => ObservationStores.Empty() with
        {
            Sessions = new AgentSessionCache(sessions ?? []),
            Claims = new ClaimSnapshot(claims ?? [])
        };

    private static RunSighting run(string? slug, string suite, int minutesAgo, bool finished = true, int exitCode = 0)
        => new(slug, RepositoryLanes.Verdict(Guid.NewGuid(), suite, "main", finished, false, finished ? exitCode : null,
            null, null, Now.AddMinutes(-minutesAgo), finished ? Now.AddMinutes(-minutesAgo + 1) : null));

    private static RepositoryLaneView lane(RepositoryLanesView view, string slug) => view.Lanes.Single(l => l.Slug == slug);

    [Fact]
    public void a_node_lands_in_the_lane_of_the_repository_it_names_and_a_publish_in_its_publisher()
    {
        var view = RepositoryLanes.For(plans(), stores(), repositories(repo("JasperFx/bobcat", "Bobcat")), [], Now);

        var critterstack = lane(view, "JasperFx/critterstack");
        critterstack.Ready.Concat(critterstack.Waiting).Select(i => i.Node).ShouldBe(["build", "polish", "take"], ignoreOrder: true);
        lane(view, "JasperFx/bobcat").Ready.Concat(lane(view, "JasperFx/bobcat").Waiting).Single().Node.ShouldBe("ship");
    }

    [Fact]
    public void slices_and_gates_appear_in_no_lane_because_they_name_no_repository()
    {
        var view = RepositoryLanes.For(plans(), stores(), repositories(), [], Now);

        view.Lanes.SelectMany(l => l.Working.Concat(l.Ready).Concat(l.Waiting)).Select(i => i.Node)
            .ShouldNotContain(n => n == "slice" || n == "gate");
    }

    [Fact]
    public void a_publish_two_repositories_claim_is_in_neither_lane_rather_than_guessed()
    {
        var view = RepositoryLanes.For(plans(), stores(),
            repositories(repo("JasperFx/bobcat", "Bobcat"), repo("JasperFx/fork", "Bobcat")), [], Now);

        view.Lanes.SelectMany(l => l.Ready.Concat(l.Waiting)).ShouldNotContain(i => i.Node == "ship");
    }

    [Fact]
    public void a_claimed_node_is_being_worked_with_the_rosters_health_and_the_holders_steps()
    {
        var view = RepositoryLanes.For(plans(),
            stores([session("s-1", SessionStates.Running, "JasperFx/critterstack")], [claim("build", "claude", "s-1")]),
            repositories(), [], Now);

        var item = lane(view, "JasperFx/critterstack").Working.ShouldHaveSingleItem();
        item.Node.ShouldBe("build");
        item.ClaimHealth.ShouldBe(ClaimHealth.Held);
        item.ClaimSession.ShouldBe("s-1");
        item.Steps.ShouldNotBeNull().ShouldHaveSingleItem().State.ShouldBe(ClaimStepStates.Done);
    }

    [Fact]
    public void an_agent_is_in_the_lane_of_its_checkouts_repository_and_one_with_none_is_still_shown()
    {
        var view = RepositoryLanes.For(plans(),
            stores([session("s-1", SessionStates.Running, "JasperFx/critterstack"), session("s-2", SessionStates.Idle, null, "/tmp/scratch")]),
            repositories(), [], Now);

        lane(view, "JasperFx/critterstack").Agents.ShouldHaveSingleItem().SessionId.ShouldBe("s-1");
        view.Unplaced.ShouldHaveSingleItem().SessionId.ShouldBe("s-2");
    }

    [Fact]
    public void a_stopped_session_holding_nothing_is_history_not_a_presence()
    {
        var view = RepositoryLanes.For(plans(),
            stores([session("gone", SessionStates.Stopped, "JasperFx/critterstack")]), repositories(), [], Now);

        lane(view, "JasperFx/critterstack").Agents.ShouldBeEmpty();
    }

    [Fact]
    public void a_closed_issue_is_counted_done_and_what_it_was_blocking_is_ready()
    {
        // Readiness is PlanStatus's own answer, so the lanes and the plan page cannot disagree.
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/critterstack#74", "issue", "closed", "t", [], [], [], false, Now));

        var view = RepositoryLanes.For(plans(), ObservationStores.Empty() with { GitHub = gitHub }, repositories(), [], Now);

        var critterstack = lane(view, "JasperFx/critterstack");
        critterstack.Done.ShouldBe(1);
        critterstack.Working.Concat(critterstack.Ready).Concat(critterstack.Waiting).ShouldNotContain(i => i.Node == "build");
        critterstack.Ready.ShouldContain(i => i.Node == "polish");
    }

    [Fact]
    public void an_issue_whose_pr_is_open_waits_on_a_merge_and_is_never_offered_as_ready_work()
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/critterstack#74", "issue", "open", "t", [], [],
            [new ClosingPr(80, "open", false, "success", HeadSha: "aaa", Base: "main")], false, Now));

        var view = RepositoryLanes.For(plans(), ObservationStores.Empty() with { GitHub = gitHub }, repositories(), [], Now);

        var critterstack = lane(view, "JasperFx/critterstack");
        critterstack.Ready.ShouldNotContain(i => i.Node == "build");
        var merging = critterstack.Merging.ShouldHaveSingleItem();
        merging.Node.ShouldBe("build");
        merging.OpenPr!.Number.ShouldBe(80);
        merging.Needs.ShouldContain("merge");
    }

    private const string PrPlan =
        """
        schema: 1
        plan: prs
        repos:
          wolverine: JasperFx/wolverine
          marten: JasperFx/marten
        nodes:
          - id: wv-6160
            kind: pr
            repo: wolverine
            pr: 6160
          - id: wv-6153
            kind: issue
            repo: wolverine
            issue: 6153
          - id: marten-5710
            kind: pr
            repo: marten
            pr: 5710
        """;

    private static RepositoryLanesView prLanes(params GitHubObservation[] observed)
    {
        var parsed = PlanParser.Parse(PrPlan);
        parsed.Errors.ShouldBeEmpty();
        var registry = new PlanRegistry([new RegisteredPlan("prs", PlanSource.Store, parsed.Document, null, Now, [])]);
        var gitHub = new GitHubStatusCache();
        foreach (var x in observed) gitHub.Upsert(x);
        return RepositoryLanes.For(registry, ObservationStores.Empty() with { GitHub = gitHub },
            repositories(repo("JasperFx/aaa-busy"), repo("JasperFx/wolverine"), repo("JasperFx/marten")),
            [run("JasperFx/aaa-busy", "Busy.Tests", 1, finished: false)], Now);
    }

    [Fact]
    public void an_open_pr_node_waits_on_a_merge_and_is_never_ready_work()
    {
        // critterstack#69: wolverine's Ready column held PR nodes with CI failing or running.
        var view = prLanes(
            new GitHubObservation("JasperFx/wolverine#6160", "pr", "open", "7.0 fixes", [], [], [], false, Now, Checks: "failure"),
            new GitHubObservation("JasperFx/wolverine#6153", "issue", "open", "t", [], [], [], false, Now));

        var wolverine = lane(view, "JasperFx/wolverine");
        wolverine.Ready.ShouldNotContain(i => i.Node == "wv-6160");
        wolverine.Merging.ShouldHaveSingleItem().OpenPr!.Number.ShouldBe(6160);
        wolverine.Ready.ShouldContain(i => i.Node == "wv-6153");
    }

    [Fact]
    public void an_item_with_no_title_of_its_own_leads_with_the_title_github_observed()
    {
        // critterstack#74: the Repositories page showed `wv-6153` where the card showed the issue's title.
        var view = prLanes(new GitHubObservation("JasperFx/wolverine#6153", "issue", "open", "Inbox partitioning regression", [], [], [], false, Now));
        lane(view, "JasperFx/wolverine").Ready.Single(i => i.Node == "wv-6153").Title.ShouldBe("Inbox partitioning regression");
    }

    [Fact]
    public void a_lane_with_something_waiting_on_a_person_comes_before_a_busier_one()
    {
        // marten's one PR is ready for review, so it is Jeremy's merge: marten leads, ahead of a lane with a run in flight.
        var view = prLanes(
            new GitHubObservation("JasperFx/marten#5710", "pr", "open", "Cold events", [], [], [], false, Now, Checks: "success"),
            new GitHubObservation("JasperFx/wolverine#6160", "pr", "open", "7.0 fixes", [], [], [], false, Now, Checks: "failure"));

        view.Lanes.First().Slug.ShouldBe("JasperFx/marten");
        RepositoryLanes.NeedsPerson(lane(view, "JasperFx/marten")).ShouldBeTrue();
        // wolverine's PR is red: no person owes it a merge yet (critterstack#61).
        RepositoryLanes.NeedsPerson(lane(view, "JasperFx/wolverine")).ShouldBeFalse();
    }

    [Fact]
    public void a_lane_made_only_by_a_session_idle_for_days_goes_with_it()
    {
        var stale = session("stale", SessionStates.Idle, "JasperFx/marten", "/code/marten") with { LastActivityAt = Now.AddDays(-3) };
        var waiting = session("asking", SessionStates.AwaitingInput, "JasperFx/weasel", "/code/weasel") with { LastActivityAt = Now.AddDays(-3) };

        var view = RepositoryLanes.For(plans(), stores([stale, waiting]), repositories(), [], Now);

        view.Lanes.ShouldNotContain(l => l.Slug == "JasperFx/marten");
        lane(view, "JasperFx/weasel").Agents.Single().SessionId.ShouldBe("asking");
    }

    [Fact]
    public void a_lane_run_carries_its_tag()
    {
        var tagged = RepositoryLanes.Verdict(Guid.NewGuid(), "CoreTests", "main", true, false, 0, 1, 0, Now, Now,
            "dotnet test -f net11.0", "train/gate/core/CoreTests.net11.0");

        tagged.Tag.ShouldBe("train/gate/core/CoreTests.net11.0");
        tagged.Framework.ShouldBe("net11.0");
    }

    [Fact]
    public void a_lane_shows_its_five_most_recent_runs_and_a_run_no_repository_resolved_for_is_in_none()
    {
        var runs = Enumerable.Range(1, 7).Select(i => run("JasperFx/critterstack", $"Run {i}", minutesAgo: i * 10))
            .Append(run(null, "Somewhere else", 1));

        var view = RepositoryLanes.For(plans(), stores(), repositories(), runs, Now);

        lane(view, "JasperFx/critterstack").Runs.Select(r => r.Suite).ShouldBe(["Run 1", "Run 2", "Run 3", "Run 4", "Run 5"]);
        view.Lanes.SelectMany(l => l.Runs).ShouldNotContain(r => r.Suite == "Somewhere else");
    }

    [Fact]
    public void case_never_splits_one_repository_into_two_lanes()
    {
        // The plan says JasperFx/critterstack; a checkout's remote may say jasperfx/critterstack.
        var view = RepositoryLanes.For(plans(),
            stores([session("s-1", SessionStates.Running, "jasperfx/critterstack")]), repositories(), [], Now);

        view.Lanes.Count(l => string.Equals(l.Slug, "JasperFx/critterstack", StringComparison.OrdinalIgnoreCase)).ShouldBe(1);
    }

    [Fact]
    public void the_busiest_lane_comes_first()
    {
        var view = RepositoryLanes.For(plans(),
            stores([session("s-1", SessionStates.Running, "JasperFx/bobcat")]),
            repositories(repo("JasperFx/aaa-quiet")), [], Now);

        view.Lanes.First().Slug.ShouldBe("JasperFx/bobcat");
        view.Lanes.Last().Slug.ShouldBe("JasperFx/aaa-quiet");
    }

    [Fact]
    public void a_run_verdict_says_orphaned_running_passed_or_failed()
    {
        RepositoryLanes.Verdict(Guid.NewGuid(), "s", null, false, true, null, null, null, null, null).Verdict.ShouldBe("orphaned");
        RepositoryLanes.Verdict(Guid.NewGuid(), "s", null, false, false, null, null, null, null, null).Verdict.ShouldBe("running");
        RepositoryLanes.Verdict(Guid.NewGuid(), "s", null, true, false, 0, null, null, null, null).Verdict.ShouldBe("passed");
        RepositoryLanes.Verdict(Guid.NewGuid(), "s", null, true, false, 1, null, null, null, null).Verdict.ShouldBe("failed");
    }
}

/// <summary>critterstack#50 and #55: two runs of one suite are told apart by the framework each ran.</summary>
public class RunFrameworkTests
{
    [Theory]
    [InlineData("net11/gate/core/CritterStack.Tests.net11.0", null, "net11.0")]
    [InlineData(null, "dotnet test --project src/CritterStack.Tests -f net10.0", "net10.0")]
    [InlineData(null, "dotnet test --framework=net11.0", "net11.0")]
    [InlineData(null, "bobcat run --target net10.0", "net10.0")]
    [InlineData("net11/gate", "dotnet test", null)]
    [InlineData(null, null, null)]
    public void a_runs_framework_comes_from_its_unit_tag_or_its_command(string? tag, string? command, string? framework)
        => CritterStack.Coordination.Repositories.RepositoryLanes.FrameworkOf(tag, command).ShouldBe(framework);
}
