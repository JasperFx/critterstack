using Shouldly;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Sessions;

namespace Stoat.Tests;

/// <summary>
/// stoat#76: an agent's runs, by the strongest link each has. Each test is named for the wrong
/// answer it refuses — mostly, crediting an agent with a run that another agent provably made.
/// </summary>
public class AgentRunsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static AgentSessionView session(string id = "s-1", string tree = "/code/stoat", params (string plan, string node)[] claims)
        => new(id, "agent", tree, tree, "stoat", "main", 1, "2", "cli", SessionStates.Running, null, Now, Now, Now, [],
            claims.Select(c => new SessionClaimView(c.plan, c.node, "agent", Now, Now.AddMinutes(30), null, ClaimHealth.Held, null, id, "session")).ToArray());

    private static AgentRunSighting run(string suite, int minutesAgo, string repository = "/code/elsewhere", string? tag = null, string? session = null)
        => new(RepositoryLanes.Verdict(Guid.NewGuid(), suite, "main", true, false, 0, 1, 0, Now.AddMinutes(-minutesAgo), Now.AddMinutes(-minutesAgo + 1)),
            repository, tag, session);

    private static string[] links(IReadOnlyList<AgentRunView> runs) => runs.Select(r => $"{r.Run.Suite}:{r.Link}").ToArray();

    [Fact]
    public void a_run_the_session_stamped_is_its_own_exactly()
    {
        links(AgentRuns.For(session(), [run("Mine", 1, session: "s-1")])).ShouldBe(["Mine:session"]);
    }

    [Fact]
    public void a_run_tagged_for_a_node_the_agent_holds_is_linked_by_the_claim()
    {
        links(AgentRuns.For(session(claims: ("train", "build")), [run("Gate", 1, tag: "train/build")])).ShouldBe(["Gate:claim"]);
    }

    [Fact]
    public void a_run_in_the_agents_checkout_is_only_inferred_and_says_so()
    {
        links(AgentRuns.For(session(), [run("Local", 1, repository: "/code/stoat/")])).ShouldBe(["Local:inferred"]);
    }

    [Fact]
    public void a_run_another_session_stamped_is_never_inferred_onto_this_one_by_its_path()
    {
        // Two agents in one checkout: the stamp says whose the run is, and the path must not overrule it.
        AgentRuns.For(session(), [run("Theirs", 1, repository: "/code/stoat", session: "s-2")]).ShouldBeEmpty();
    }

    [Fact]
    public void each_run_appears_once_under_its_strongest_link()
    {
        var runs = AgentRuns.For(session(claims: ("train", "build")),
            [run("All three", 1, repository: "/code/stoat", tag: "train/build", session: "s-1")]);

        links(runs).ShouldBe(["All three:session"]);
    }

    [Fact]
    public void runs_with_no_link_are_left_out_and_the_rest_are_newest_first()
    {
        var runs = AgentRuns.For(session(), [
            run("Old", 30, session: "s-1"),
            run("Unrelated", 5),
            run("New", 2, repository: "/code/stoat"),
        ]);

        links(runs).ShouldBe(["New:inferred", "Old:session"]);
    }

    [Fact]
    public void a_run_tagged_for_one_of_a_held_gates_steps_is_the_claims_too()
    {
        // stoat#99: `gate exec --step` runs a suite under {plan}/{node}/{step}.
        links(AgentRuns.For(session(claims: ("train", "gate")), [run("Postgres", 1, tag: "train/gate/postgres")])).ShouldBe(["Postgres:claim"]);
        // ...and a tag that merely starts with the same letters is not.
        links(AgentRuns.For(session(claims: ("train", "gate")), [run("Other", 1, tag: "train/gateway")])).ShouldBeEmpty();
    }
}
