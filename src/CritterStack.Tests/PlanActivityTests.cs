using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// The two plan-level signals the plans list is ordered and decorated by, kept apart.
/// <c>Live</c> is "an agent is working this right now"; <c>LastActivityAt</c> is "when did this plan
/// last move". Each refuses a specific wrong answer, and the tests are named for those.
/// </summary>
public class PlanActivityTests
{
    private static readonly DateTimeOffset Edited = DateTimeOffset.UtcNow.AddHours(-3);

    private const string Plan =
        """
        schema: 1
        plan: work
        repos:
          critterstack: JasperFx/critterstack
        nodes:
          - id: parser
            kind: issue
            repo: critterstack
            issue: 71
          - id: suite
            kind: test-run-gate
        """;

    private static PlanRegistry registry()
    {
        var parsed = PlanParser.Parse(Plan);
        parsed.Errors.ShouldBeEmpty();
        return new PlanRegistry([new RegisteredPlan("work", PlanSource.Store, parsed.Document, null, Edited, [])]);
    }

    private static NodeClaim claim(string session, DateTimeOffset claimedAt, DateTimeOffset? lastActivity = null, bool released = false)
        => new()
        {
            Id = NodeClaim.KeyFor("work", "parser"),
            Plan = "work",
            NodeId = "parser",
            Agent = "agent-a",
            ClaimedAt = claimedAt,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(25),
            Session = session,
            LastActivityAt = lastActivity,
            Released = released
        };

    private static AgentSessionObservation session(string state)
        => new("s-1", "agent", "/code/critterstack", "/code/critterstack", "critterstack", true, "main", 42, "2.1.0", "cli",
            state, null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [], DateTimeOffset.UtcNow);

    private static PlanStatusView status(ObservationStores stores) => PlanStatus.ForAll(registry(), stores)["work"];

    [Fact]
    public void a_plan_whose_claim_is_held_by_a_running_session_is_live()
    {
        var view = status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddMinutes(-5))]),
            Sessions = new AgentSessionCache([session(SessionStates.Running)])
        });

        view.Live.ShouldBeTrue();
    }

    [Fact]
    public void a_stalled_claim_never_makes_a_plan_live()
    {
        // The wait-trap: the agent is alive and doing nothing. A spinner for it would say the
        // opposite of the truth, so the roster's health decides, not the claim's existence.
        var view = status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddMinutes(-5))]),
            Sessions = new AgentSessionCache([session(SessionStates.Idle)])
        });

        view.Nodes.Single(x => x.Id == "parser").ClaimHealth.ShouldBe(ClaimHealth.Stalled);
        view.Live.ShouldBeFalse();
    }

    [Fact]
    public void with_nothing_observed_or_claimed_a_plan_last_moved_when_it_was_edited()
    {
        status(ObservationStores.Empty()).LastActivityAt.ShouldBe(Edited);
    }

    [Fact]
    public void claim_activity_after_the_edit_is_when_the_plan_last_moved()
    {
        var renewed = DateTimeOffset.UtcNow.AddMinutes(-2);
        var view = status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddHours(-1), lastActivity: renewed)])
        });

        view.LastActivityAt.ShouldBe(renewed);
    }

    [Fact]
    public void a_released_claim_still_counts_as_activity()
    {
        // Releasing is a claim event. It drops out of "who holds this", not out of "when did this move".
        var released = DateTimeOffset.UtcNow.AddMinutes(-1);
        var view = status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddHours(-1), lastActivity: released, released: true)])
        });

        view.Nodes.Single(x => x.Id == "parser").ClaimedBy.ShouldBeNull();
        view.LastActivityAt.ShouldBe(released);
    }

    [Fact]
    public void a_claim_snapshot_from_before_the_field_existed_falls_back_to_when_it_was_claimed()
    {
        var claimed = DateTimeOffset.UtcNow.AddMinutes(-10);
        status(ObservationStores.Empty() with { Claims = new ClaimSnapshot([claim("s-1", claimed)]) })
            .LastActivityAt.ShouldBe(claimed);
    }

    [Fact]
    public void an_observed_change_to_an_issue_counts()
    {
        var observed = DateTimeOffset.UtcNow.AddMinutes(-4);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/critterstack#71", "issue", "CLOSED", "t", [], [], [], false, observed));

        status(ObservationStores.Empty() with { GitHub = gitHub }).LastActivityAt.ShouldBe(observed);
    }

    [Fact]
    public void a_nodes_own_activity_is_its_newest_observation_or_claim_activity_and_never_another_nodes()
    {
        // The table's last-activity column (critterstack#13): one card's time, never the plan's.
        var observed = DateTimeOffset.UtcNow.AddHours(-2);
        var renewed = DateTimeOffset.UtcNow.AddMinutes(-3);
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/critterstack#71", "issue", "OPEN", "t", [], [], [], false, observed));

        var view = status(ObservationStores.Empty() with { GitHub = gitHub });
        view.Nodes.Single(x => x.Id == "parser").ActivityAt.ShouldBe(observed);
        view.Nodes.Single(x => x.Id == "suite").ActivityAt.ShouldBeNull();

        var claimed = status(ObservationStores.Empty() with
        {
            GitHub = gitHub,
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddHours(-1), lastActivity: renewed)])
        });
        claimed.Nodes.Single(x => x.Id == "parser").ActivityAt.ShouldBe(renewed);
        claimed.Nodes.Single(x => x.Id == "suite").ActivityAt.ShouldBeNull();
    }

    [Fact]
    public void a_released_claim_still_counts_as_a_nodes_own_activity()
    {
        var released = DateTimeOffset.UtcNow.AddMinutes(-1);
        var view = status(ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim("s-1", DateTimeOffset.UtcNow.AddHours(-1), lastActivity: released, released: true)])
        });

        view.Nodes.Single(x => x.Id == "parser").ActivityAt.ShouldBe(released);
    }

    [Fact]
    public void a_suite_run_counts_only_for_the_plan_whose_gate_it_ran_for()
    {
        // The run observation is ONE stream for every run on the box; what keeps it from making
        // every gated plan look busy is the gate's correlation by run tag.
        var started = DateTimeOffset.UtcNow.AddMinutes(-1);
        BobcatRun run(string tag) => new(Guid.NewGuid(), "CritterStack.Specs", false, false, null, started, tag, 10, 3, null, null, null, null);

        ObservationStores withRun(string tag)
        {
            var runs = new BobcatStatusCache();
            runs.Upsert(new BobcatObservation([run(tag)], null, DateTimeOffset.UtcNow));
            return ObservationStores.Empty() with { Runs = runs };
        }

        status(withRun("someone-else/gate")).LastActivityAt.ShouldBe(Edited);
        status(withRun("work/suite")).LastActivityAt.ShouldBe(started);
    }
}
