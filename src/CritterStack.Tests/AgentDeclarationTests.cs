using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// — where declarations meet observations. Each merge rule refuses a specific wrong answer,
/// and each test is named for the answer it refuses, the convention <c>HookSidecarTests</c> set.
/// </summary>
public class AgentDeclarationMergeTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
    private const string ThisBox = "studio";

    private static AgentDeclaration declaration(
        string session = "s-remote", string host = "buildbox", bool departed = false, int minutesLeft = 5) =>
        new()
        {
            Id = AgentDeclaration.KeyFor(session),
            SessionId = session,
            Agent = "codex",
            Host = host,
            Cwd = "/code/critterstack",
            Repository = "JasperFx/critterstack",
            Branch = "main",
            Intent = "build ",
            Activity = "writing tests",
            DeclaredAt = Now.AddMinutes(-20),
            LastReportedAt = Now.AddMinutes(-1),
            ExpiresAt = departed ? Now.AddMinutes(-1) : Now.AddMinutes(minutesLeft),
            Departed = departed
        };

    private static AgentSessionObservation observed(string session, string state, string? stopCause = null) =>
        new(session, "claude", "/code/critterstack", "/code/critterstack", "critterstack", TreeExists: true, Branch: "main", Pid: 4242,
            Version: "2.1.0", Entrypoint: "cli", State: state, StopCause: stopCause, StartedAt: Now.AddHours(-1),
            LastActivityAt: Now.AddMinutes(-30), SubAgents: [], ObservedAt: Now);

    private static AgentSessionCache merge(AgentSessionCache observed, params AgentDeclaration[] declared)
        => AgentDeclarations.Merge(observed, new AgentDeclarationCache(declared), Now, ThisBox);

    [Fact]
    public void a_declaration_never_revives_a_session_the_probe_found_stopped()
    {
        // The killed agent's last heartbeat still has minutes on its lease. Letting it speak would
        // render a dead agent as working — the failure the roster exists to catch.
        var sessions = merge(
            new AgentSessionCache([observed("s-1", SessionStates.Stopped, StopCauses.KilledMidTurn)]),
            declaration(session: "s-1", minutesLeft: 9));

        var session = sessions.Find("s-1")!;
        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.KilledMidTurn);
        session.Provenance.ShouldBe(SessionProvenance.Observed);
    }

    [Fact]
    public void a_lapsed_declaration_never_stops_a_session_the_probe_sees_running()
    {
        // The other direction of the same rule: observation wins liveness both ways. An agent that
        // simply forgot to heartbeat is still alive if its process is.
        var sessions = merge(
            new AgentSessionCache([observed("s-1", SessionStates.Running)]),
            declaration(session: "s-1", minutesLeft: -5));

        sessions.Find("s-1")!.State.ShouldBe(SessionStates.Running);
    }

    [Fact]
    public void a_declaration_nothing_observes_is_on_the_roster_and_running_while_its_lease_holds()
    {
        var session = merge(new AgentSessionCache(), declaration()).Find("s-remote")!;

        session.State.ShouldBe(SessionStates.Running);
        session.Provenance.ShouldBe(SessionProvenance.Declared);
        session.Project.ShouldBe("critterstack");
        session.Branch.ShouldBe("main");
    }

    [Fact]
    public void a_declared_agent_that_stops_declaring_ages_out_as_lapsed_rather_than_lingering()
    {
        var session = merge(new AgentSessionCache(), declaration(minutesLeft: -1)).Find("s-remote")!;

        session.State.ShouldBe(SessionStates.Stopped);
        session.StopCause.ShouldBe(StopCauses.Lapsed);
    }

    [Fact]
    public void a_departed_agent_reads_as_departed_not_as_lapsed()
    {
        merge(new AgentSessionCache(), declaration(departed: true)).Find("s-remote")!
            .StopCause.ShouldBe(StopCauses.Departed);
    }

    [Fact]
    public void a_path_on_another_box_is_not_the_same_tree_as_that_path_here()
    {
        // /code/critterstack on the build box and /code/critterstack on this machine are two checkouts. Reading
        // them as one tree would mint a contested tree nobody is contesting.
        var sessions = merge(
            new AgentSessionCache([observed("s-local", SessionStates.Running)]),
            declaration(session: "s-remote", host: "buildbox"));

        sessions.Find("s-remote")!.Tree.ShouldBe("buildbox:/code/critterstack");
        sessions.Find("s-local")!.Tree.ShouldBe("/code/critterstack");
    }

    [Fact]
    public void a_declaration_from_this_box_keeps_its_plain_path_so_a_real_contest_is_still_seen()
    {
        // A non-Claude agent declaring from this machine, in a tree a Claude session is also in: that
        // IS two agents in one checkout, and qualifying the path would hide it.
        AgentDeclarations.TreeFor(declaration(host: "STUDIO"), ThisBox).ShouldBe("/code/critterstack");
    }
}

public class AgentDeclarationRosterTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);

    private static RegisteredPlan plan()
    {
        var result = PlanParser.Parse(
            """
            schema: 1
            plan: coord
            nodes:
              - id: build
                kind: issue
                repo: JasperFx/critterstack
            """);
        result.Errors.ShouldBeEmpty();
        return new RegisteredPlan("coord", PlanSource.Store, result.Document, null, Now, []);
    }

    private static NodeClaim claim(string? session) => new()
    {
        Id = NodeClaim.KeyFor("coord", "build"), Plan = "coord", NodeId = "build", Agent = "codex",
        ClaimedAt = Now.AddMinutes(-5), ExpiresAt = Now.AddMinutes(25), Session = session
    };

    private static ObservationStores stores(AgentDeclaration declared, NodeClaim claim)
    {
        var declarations = new AgentDeclarationCache([declared]);
        return ObservationStores.Empty() with
        {
            Claims = new ClaimSnapshot([claim]),
            Sessions = AgentDeclarations.Merge(new AgentSessionCache(), declarations, Now, "studio"),
            Declarations = declarations
        };
    }

    private static AgentDeclaration remote(int minutesLeft) => new()
    {
        Id = AgentDeclaration.KeyFor("s-remote"), SessionId = "s-remote", Agent = "codex", Host = "buildbox",
        Cwd = "/code/critterstack", Repository = "JasperFx/critterstack", Intent = "build it", Activity = "running specs",
        DeclaredAt = Now.AddMinutes(-20), LastReportedAt = Now.AddMinutes(-1), ExpiresAt = Now.AddMinutes(minutesLeft)
    };

    [Fact]
    public void an_off_box_agent_holding_a_claim_reads_as_held_with_what_it_says_it_is_doing()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]), stores(remote(5), claim("s-remote")), Now);

        var session = roster.Sessions.ShouldHaveSingleItem();
        session.Provenance.ShouldBe(SessionProvenance.Declared);
        session.Declaration.ShouldNotBeNull().Activity.ShouldBe("running specs");
        session.Declaration.Host.ShouldBe("buildbox");
        session.Claims.ShouldHaveSingleItem().Health.ShouldBe(ClaimHealth.Held);
    }

    [Fact]
    public void the_claim_of_an_agent_that_stopped_declaring_is_orphaned_and_says_why()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]), stores(remote(-1), claim("s-remote")), Now);

        var held = roster.Sessions.ShouldHaveSingleItem().Claims.ShouldHaveSingleItem();
        held.Health.ShouldBe(ClaimHealth.Orphaned);
        held.Reason.ShouldBe("the agent holding this claim stopped declaring itself — its lease ran out");
    }

    [Fact]
    public void a_claim_naming_no_session_still_finds_a_declared_agent_by_its_repository()
    {
        var roster = AgentRoster.For(new PlanRegistry([plan()]), stores(remote(5), claim(session: null)), Now);

        roster.UnlinkedClaims.ShouldBeEmpty();
        roster.Sessions.Single().Claims.Single().Link.ShouldBe(AgentSessionCache.LinkedByTree);
    }
}
