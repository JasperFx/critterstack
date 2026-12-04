using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// A plan's per-repository pills, <c>done/total</c>. They count through
/// <see cref="RepositoryAttribution"/>, the same rule as the repository lanes, so a pill and a lane
/// can never disagree about what belongs to a repository.
/// </summary>
public class RepositoryPillTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private const string Plan =
        """
        schema: 1
        plan: train
        repos:
          critterstack: JasperFx/critterstack
        nodes:
          - id: one
            kind: issue
            repo: critterstack
            issue: 1
          - id: two
            kind: issue
            repo: JasperFx/critterstack
            issue: 2
          - id: ship
            kind: publish
            package: Bobcat
            bump: minor
          - id: gate
            kind: test-run-gate
        """;

    private static PlanStatusView status(ObservationStores stores)
    {
        var parsed = PlanParser.Parse(Plan);
        parsed.Errors.ShouldBeEmpty();
        var registry = new PlanRegistry([new RegisteredPlan("train", PlanSource.Store, parsed.Document, null, Now, [])]);
        return PlanStatus.ForAll(registry, stores)["train"];
    }

    private static RepositoryRegistry publishing(string slug, string package)
        => new([new RepositoryRecord { Id = RepositoryRecord.KeyFor(slug), Slug = slug, Publishes = [package] }]);

    [Fact]
    public void each_repository_counts_its_nodes_done_out_of_total()
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/critterstack#1", "issue", "closed", "t", [], [], [], false, Now));

        var pills = status(ObservationStores.Empty() with { GitHub = gitHub }).Repositories;

        // "JasperFx/critterstack" and "JasperFx/critterstack" are one repository: case never splits a pill.
        pills.First().ShouldBe(new RepositoryPillView("JasperFx/critterstack", 1, 2, false));
    }

    [Fact]
    public void a_publish_counts_for_the_repository_that_declares_it_publishes_the_package()
    {
        var pills = status(ObservationStores.Empty() with { Repositories = publishing("JasperFx/bobcat", "Bobcat") }).Repositories;

        pills.ShouldContain(new RepositoryPillView("JasperFx/bobcat", 0, 1, false));
        pills.Single(p => p.Repository is null).Total.ShouldBe(1); // only the gate is plan-level now
    }

    [Fact]
    public void a_card_names_its_repository_exactly_as_its_pill_does()
    {
        var view = status(ObservationStores.Empty());

        // "two" says JasperFx/critterstack. A client joining cards to pills must not need to know case never splits a repository.
        view.Nodes.Single(x => x.Id == "two").Repository.ShouldBe("JasperFx/critterstack");
        foreach (var pill in view.Repositories)
        {
            view.Nodes.Count(x => x.Repository == pill.Repository).ShouldBe(pill.Total);
        }
    }

    [Fact]
    public void a_publish_is_on_the_card_of_the_one_repository_that_declares_it_and_nothing_else_is_guessed()
    {
        var byId = (ObservationStores stores) => status(stores).Nodes.ToDictionary(x => x.Id);

        byId(ObservationStores.Empty() with { Repositories = publishing("JasperFx/bobcat", "Bobcat") })["ship"].Repository.ShouldBe("JasperFx/bobcat");

        var unclaimed = byId(ObservationStores.Empty());
        unclaimed["ship"].Repository.ShouldBeNull();
        unclaimed["gate"].Repository.ShouldBeNull();
    }

    [Fact]
    public void gates_and_unclaimed_publishes_share_one_plan_level_pill_and_it_comes_last()
    {
        var pills = status(ObservationStores.Empty()).Repositories;

        pills.Last().ShouldBe(new RepositoryPillView(null, 0, 2, false));
        pills.Sum(p => p.Total).ShouldBe(4); // every node counted exactly once
    }

    [Fact]
    public void a_pill_is_live_only_while_an_agent_is_actually_on_one_of_its_nodes()
    {
        var claim = new NodeClaim
        {
            Id = NodeClaim.KeyFor("train", "two"), Plan = "train", NodeId = "two", Agent = "a",
            ClaimedAt = Now.AddMinutes(-5), ExpiresAt = Now.AddMinutes(25), Session = "s-1"
        };

        AgentSessionObservation session(string state) =>
            new("s-1", "a", "/code/critterstack", "/code/critterstack", "critterstack", true, "main", 1, "2", "cli", state, null, Now, Now, [], Now);

        status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim]), Sessions = new AgentSessionCache([session(SessionStates.Running)])
        }).Repositories.First().Live.ShouldBeTrue();

        // Stalled is a claim nobody is working, so it does not spin.
        status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim]), Sessions = new AgentSessionCache([session(SessionStates.Idle)])
        }).Repositories.First().Live.ShouldBeFalse();
    }
}
