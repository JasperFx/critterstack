using Shouldly;
using CritterStack.Coordination.Repositories;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// an agent's runs, by the strongest link each has. Each test is named for the wrong
/// answer it refuses — mostly, crediting an agent with a run that another agent provably made.
/// </summary>
public class AgentRunsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static AgentSessionView session(string id = "s-1", string tree = "/code/critterstack", params (string plan, string node)[] claims)
        => new(id, "agent", tree, tree, "critterstack", "main", 1, "2", "cli", SessionStates.Running, null, Now, Now, Now, [],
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
        links(AgentRuns.For(session(), [run("Local", 1, repository: "/code/critterstack/")])).ShouldBe(["Local:inferred"]);
    }

    [Fact]
    public void a_run_another_session_stamped_is_never_inferred_onto_this_one_by_its_path()
    {
        // Two agents in one checkout: the stamp says whose the run is, and the path must not overrule it.
        AgentRuns.For(session(), [run("Theirs", 1, repository: "/code/critterstack", session: "s-2")]).ShouldBeEmpty();
    }

    [Fact]
    public void each_run_appears_once_under_its_strongest_link()
    {
        var runs = AgentRuns.For(session(claims: ("train", "build")),
            [run("All three", 1, repository: "/code/critterstack", tag: "train/build", session: "s-1")]);

        links(runs).ShouldBe(["All three:session"]);
    }

    [Fact]
    public void runs_with_no_link_are_left_out_and_the_rest_are_newest_first()
    {
        var runs = AgentRuns.For(session(), [
            run("Old", 30, session: "s-1"),
            run("Unrelated", 5),
            run("New", 2, repository: "/code/critterstack"),
        ]);

        links(runs).ShouldBe(["New:inferred", "Old:session"]);
    }

    [Fact]
    public void a_run_tagged_for_one_of_a_held_gates_steps_is_the_claims_too()
    {
        // `gate exec --step` runs a suite under {plan}/{node}/{step}.
        links(AgentRuns.For(session(claims: ("train", "gate")), [run("Postgres", 1, tag: "train/gate/postgres")])).ShouldBe(["Postgres:claim"]);
        // ...and a tag that merely starts with the same letters is not.
        links(AgentRuns.For(session(claims: ("train", "gate")), [run("Other", 1, tag: "train/gateway")])).ShouldBeEmpty();
    }

    // ------------------------------------------------------------------- critterstack#17: live progress, the board, a gone session

    [Fact]
    public void a_run_in_flight_carries_the_consoles_live_count_and_its_link_on_the_console()
    {
        var running = run("Running", 1, session: "s-1") with { Progress = new CritterStack.Coordination.Gates.LiveRunProgress(Guid.NewGuid(), 37, 120, 2, 0, null) };

        var view = AgentRuns.For(session(), [running]).ShouldHaveSingleItem();

        view.Progress.ShouldNotBeNull().Done.ShouldBe(37);
        view.Href.ShouldBe($"/runs/{running.Run.RunId}");
    }

    [Fact]
    public void a_session_the_roster_no_longer_lists_keeps_only_the_runs_stamped_with_its_id()
    {
        // With no roster entry there is no checkout or claim to infer from: only the stamp says whose a run is.
        links(AgentRuns.Stamped("s-gone", [run("Mine", 1, session: "s-gone"), run("Theirs", 2, session: "s-2"), run("Nobody's", 3)]))
            .ShouldBe(["Mine:session"]);
    }

    [Fact]
    public void the_board_shows_at_most_three_runs_a_session_and_no_session_that_ran_nothing()
    {
        var runs = Enumerable.Range(1, 5).Select(i => run($"Run{i}", i, session: "s-1")).ToList();

        var board = AgentRuns.ForBoard([session(), session("s-quiet", "/code/quiet")], runs);

        board.Keys.ShouldBe(["s-1"]);
        board["s-1"].Select(x => x.Run.Suite).ShouldBe(["Run1", "Run2", "Run3"]);
    }
}
