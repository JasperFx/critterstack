using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// The join, on its own: sessions × claims × plans, with no store and no filesystem. Everything
/// worth knowing here is cross-source — a claim alone cannot be stalled and a session alone cannot
/// be orphaning anything — so this is where the fourth source earns its place.
/// </summary>
public class AgentRosterTests
{
    private const string Plan =
        """
        schema: 1
        plan: work
        repos:
          bobcat: JasperFx/bobcat
          marten: JasperFx/marten
        nodes:
          - id: parser
            kind: issue
            repo: bobcat
            issue: 1
          - id: linq
            kind: issue
            repo: marten
            issue: 2
          - id: ship
            kind: publish
            package: X
            bump: minor
        """;

    private static PlanRegistry registry(string yaml = Plan)
    {
        var result = PlanParser.Parse(yaml);
        result.Errors.ShouldBeEmpty();
        return new PlanRegistry([new RegisteredPlan("work", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, [])]);
    }

    private static NodeClaim claim(string node, string agent, string? session = null)
        => new()
        {
            Id = NodeClaim.KeyFor("work", node),
            Plan = "work",
            NodeId = node,
            Agent = agent,
            ClaimedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(25),
            Session = session
        };

    private static AgentSessionObservation session(
        string id, string state, string? cause = null, string tree = "/code/bobcat", string project = "bobcat")
        => new(id, id, tree, tree, project, true, "main", 100, "2.1.238", "cli",
            state, cause, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow);

    private static ObservationStores stores(
        IEnumerable<AgentSessionObservation> sessions, IEnumerable<NodeClaim> claims)
        => ObservationStores.Empty() with
        {
            Sessions = new AgentSessionCache(sessions),
            Claims = new ClaimSnapshot(claims)
        };

    [Fact]
    public void sessions_are_ordered_most_recently_active_first()
    {
        // Deliberately inserted oldest-first; the roster must flip them.
        AgentSessionObservation at(string id, int minutesAgo) =>
            new(id, id, "/code/bobcat", "/code/bobcat", "bobcat", true, "main", 100, "2.1", "cli",
                SessionStates.Stopped, StopCauses.EndedIdle,
                DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
                [], DateTimeOffset.UtcNow);

        var roster = AgentRoster.For(
            registry(), stores([at("old", 120), at("newest", 1), at("middle", 30)], []));

        roster.Sessions.Select(x => x.SessionId).ShouldBe(["newest", "middle", "old"]);
    }

    [Fact]
    public void a_claim_held_by_a_running_session_is_healthy()
    {
        var roster = AgentRoster.For(
            registry(), stores([session("s1", SessionStates.Running)], [claim("parser", "agent-a", "s1")]));

        var view = roster.Sessions.ShouldHaveSingleItem();
        var held = view.Claims.ShouldHaveSingleItem();

        held.Node.ShouldBe("parser");
        held.Health.ShouldBe(ClaimHealth.Held);
        held.Link.ShouldBe(AgentSessionCache.LinkedBySession);
        held.Reason.ShouldBeNull();
    }

    [Fact]
    public void a_claim_held_by_an_idle_session_is_the_wait_trap()
    {
        var roster = AgentRoster.For(
            registry(), stores([session("s1", SessionStates.Idle)], [claim("parser", "agent-a", "s1")]));

        var held = roster.Sessions.Single().Claims.ShouldHaveSingleItem();

        held.Health.ShouldBe(ClaimHealth.Stalled);
        held.Reason.ShouldContain("idle");
    }

    [Fact]
    public void a_claim_held_by_a_stopped_session_is_orphaned_with_the_reason_it_stopped()
    {
        var roster = AgentRoster.For(
            registry(),
            stores([session("s1", SessionStates.Stopped, StopCauses.UserInterrupted)],
                [claim("parser", "agent-a", "s1")]));

        var held = roster.Sessions.Single().Claims.ShouldHaveSingleItem();

        held.Health.ShouldBe(ClaimHealth.Orphaned);
        held.Reason.ShouldContain("stopped by a user");
    }

    [Fact]
    public void every_stop_cause_reaches_the_claim_as_words()
    {
        AgentRoster.Assess(session("s", SessionStates.Stopped, StopCauses.KilledMidTurn))
            .Reason.ShouldContain("in flight");
        AgentRoster.Assess(session("s", SessionStates.Stopped, StopCauses.EndedIdle))
            .Reason.ShouldContain("between turns");
        AgentRoster.Assess(session("s", SessionStates.Stopped, StopCauses.UserExited))
            .Reason.ShouldContain("orderly quit");
        AgentRoster.Assess(session("s", SessionStates.Stopped, StopCauses.Unknown))
            .Reason.ShouldContain("gone");
    }

    [Fact]
    public void a_claim_naming_no_session_is_matched_by_the_repository_and_says_it_inferred()
    {
        var roster = AgentRoster.For(
            registry(),
            stores([session("s1", SessionStates.Running, tree: "/code/bobcat", project: "bobcat")],
                [claim("parser", "agent-a")]));

        var held = roster.Sessions.Single().Claims.ShouldHaveSingleItem();

        held.Link.ShouldBe(AgentSessionCache.LinkedByTree);
        held.SessionId.ShouldBe("s1");
        roster.UnlinkedClaims.ShouldBeEmpty();
    }

    [Fact]
    public void two_live_sessions_on_one_repository_refuse_to_be_guessed_between()
    {
        var roster = AgentRoster.For(
            registry(),
            stores(
                [
                    session("s1", SessionStates.Running, tree: "/code/bobcat", project: "bobcat"),
                    session("s2", SessionStates.Running, tree: "/code/bobcat/.claude/worktrees/wt", project: "bobcat")
                ],
                [claim("parser", "agent-a")]));

        var unlinked = roster.UnlinkedClaims.ShouldHaveSingleItem();
        unlinked.Health.ShouldBe(ClaimHealth.Unlinked);
        roster.Sessions.SelectMany(x => x.Claims).ShouldBeEmpty();
    }

    [Fact]
    public void a_named_session_nobody_has_observed_is_unlinked_rather_than_matched_by_repository()
    {
        // Naming a session is a stronger statement than the repository guess, so a name that does
        // not resolve must not silently fall back to one — that would be inventing a link.
        var roster = AgentRoster.For(
            registry(),
            stores([session("s1", SessionStates.Running)], [claim("parser", "agent-a", "gone")]));

        roster.UnlinkedClaims.ShouldHaveSingleItem().Health.ShouldBe(ClaimHealth.Unlinked);
    }

    [Fact]
    public void a_claim_on_a_node_with_no_repository_is_unlinked_unless_it_named_a_session()
    {
        var roster = AgentRoster.For(
            registry(), stores([session("s1", SessionStates.Running)], [claim("ship", "agent-a")]));

        roster.UnlinkedClaims.ShouldHaveSingleItem().Node.ShouldBe("ship");
    }

    [Fact]
    public void an_expired_claim_never_reaches_the_roster_at_all()
    {
        var dead = claim("parser", "agent-a", "s1");
        dead.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);

        var roster = AgentRoster.For(registry(), stores([session("s1", SessionStates.Stopped)], [dead]));

        roster.Sessions.Single().Claims.ShouldBeEmpty();
        roster.UnlinkedClaims.ShouldBeEmpty();
    }

    [Fact]
    public void two_live_sessions_in_one_tree_are_contested()
    {
        var roster = AgentRoster.For(
            registry(),
            stores(
                [
                    session("s1", SessionStates.Running, tree: "/code/bobcat"),
                    session("s2", SessionStates.Idle, tree: "/code/bobcat")
                ],
                []));

        var tree = roster.Trees.ShouldHaveSingleItem();
        tree.Owners.ShouldBe(["s1", "s2"]);
        tree.Contested.ShouldBeTrue();
        tree.NeedsCleanup.ShouldBeFalse();
    }

    [Fact]
    public void two_sessions_idle_for_days_in_one_folder_contest_nothing()
    {
        // critterstack#50: nearly every checkout read CONTESTED because two desktop sessions idle for days shared it.
        AgentSessionObservation idle(string id, int daysAgo) => session(id, SessionStates.Idle) with
        {
            LastActivityAt = DateTimeOffset.UtcNow.AddDays(-daysAgo)
        };

        var quiet = AgentRoster.For(registry(), stores([idle("s1", 3), idle("s2", 5)], [])).Trees.ShouldHaveSingleItem();
        quiet.Owners.ShouldBe(["s1", "s2"]);
        quiet.Contested.ShouldBeFalse();

        // One of them back at work is still one: it takes two at work.
        AgentRoster.For(registry(), stores([session("s1", SessionStates.Running), idle("s2", 5)], [])).Trees.Single().Contested.ShouldBeFalse();
    }

    [Fact]
    public void a_worktree_whose_only_session_died_needs_cleanup()
    {
        var roster = AgentRoster.For(
            registry(),
            stores(
                [session("s1", SessionStates.Stopped, StopCauses.KilledMidTurn,
                    tree: "/code/bobcat/.claude/worktrees/wt")],
                []));

        var tree = roster.Trees.ShouldHaveSingleItem();
        tree.Owners.ShouldBeEmpty();
        tree.Released.ShouldBe(["s1"]);
        tree.NeedsCleanup.ShouldBeTrue();
    }

    [Fact]
    public void an_ordinary_checkout_a_session_left_is_not_something_to_clean_up()
    {
        var roster = AgentRoster.For(
            registry(),
            stores([session("s1", SessionStates.Stopped, StopCauses.EndedIdle, tree: "/code/bobcat")], []));

        roster.Trees.ShouldHaveSingleItem().NeedsCleanup.ShouldBeFalse();
    }

    [Fact]
    public void a_worktree_already_deleted_is_not_something_to_clean_up_either()
    {
        var gone = session("s1", SessionStates.Stopped, StopCauses.KilledMidTurn,
            tree: "/code/bobcat/.claude/worktrees/wt") with { TreeExists = false };

        AgentRoster.For(registry(), stores([gone], [])).Trees
            .ShouldHaveSingleItem().NeedsCleanup.ShouldBeFalse();
    }

    [Fact]
    public void one_session_can_be_found_by_id()
    {
        var snapshot = stores(
            [session("s1", SessionStates.Running), session("s2", SessionStates.Idle)],
            [claim("parser", "agent-a", "s2")]);

        AgentRoster.Find(registry(), snapshot, "s2")!.Claims.ShouldHaveSingleItem().Health.ShouldBe(ClaimHealth.Stalled);
        AgentRoster.Find(registry(), snapshot, "nope").ShouldBeNull();
    }

    [Fact]
    public void the_node_card_carries_the_same_verdict_the_roster_does()
    {
        var result = PlanParser.Parse(Plan);
        var plan = new RegisteredPlan("work", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);

        var view = PlanStatus.For(plan, stores(
            [session("s1", SessionStates.Stopped, StopCauses.KilledMidTurn)],
            [claim("parser", "agent-a", "s1")]));

        var node = view.Nodes.Single(x => x.Id == "parser");

        node.ClaimedBy.ShouldBe("agent-a");
        node.ClaimHealth.ShouldBe(ClaimHealth.Orphaned);
        node.ClaimSession.ShouldBe("s1");
        node.ClaimHealthReason.ShouldContain("in flight");
    }

    [Fact]
    public void a_stalled_claim_is_still_a_claim()
    {
        var result = PlanParser.Parse(Plan);
        var plan = new RegisteredPlan("work", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);

        // Marking is the whole intervention: the lease releases claims, not the roster's opinion of
        // how busy a session looks.
        var view = PlanStatus.For(plan, stores(
            [session("s1", SessionStates.Idle)], [claim("parser", "agent-a", "s1")]));

        var node = view.Nodes.Single(x => x.Id == "parser");
        node.ClaimHealth.ShouldBe(ClaimHealth.Stalled);
        node.ClaimedBy.ShouldBe("agent-a");
    }

    [Fact]
    public void a_claim_with_no_session_behind_it_says_so_rather_than_implying_health()
    {
        var result = PlanParser.Parse(Plan);
        var plan = new RegisteredPlan("work", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);

        var view = PlanStatus.For(plan, stores([], [claim("parser", "agent-a")]));

        view.Nodes.Single(x => x.Id == "parser").ClaimHealth.ShouldBe(ClaimHealth.Unlinked);
    }
}
