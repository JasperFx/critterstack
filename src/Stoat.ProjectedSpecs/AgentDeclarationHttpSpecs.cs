using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination.Sessions;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#53 over REST alone — the path an agent on another box, or one with no MCP client, will
/// actually take. Declare, show up on the roster with its provenance named, be refused another
/// agent's identity, and leave. The merge rules themselves are pinned in
/// <c>AgentDeclarationMergeTests</c>; these specs pin the wire an agent sees.
/// </summary>
[BobcatFeature("Agent Declaration Http"), BobcatScenario]
public class AgentDeclarationHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // Deserialization targets, deliberately local: these pin the WIRE, not the server types.
    private record Declared(bool Recorded, DeclaredDetail Declaration);
    private record DeclaredDetail(string Agent, string Host, string? Activity, bool Live);
    private record Conflict(string HeldBy);
    private record Refusal(List<string> Errors);
    private record RosterSession(string SessionId, string State, string? StopCause, string Provenance, string? Tree, DeclaredDetail? Declaration);
    private record Roster(List<RosterSession> Sessions);

    private Task<Declared> declare(string session, string agent, string? activity = "writing tests")
        => post<Declared>($"/api/agents/{session}/declare",
            new DeclareAgentRequest(agent, "buildbox", "/code/stoat", "JasperFx/stoat", "main", "build stoat#53", activity), 200);

    private async Task<T> post<T>(string url, object body, int status)
    {
        var result = await Host.Scenario(x =>
        {
            x.Post.Json(body).ToUrl(url);
            x.StatusCodeShouldBe(status);
        });
        return (await result.ReadAsJsonAsync<T>())!;
    }

    private async Task<RosterSession> rosterEntry(string sessionId)
        => (await Host.GetAsJson<Roster>("/api/agents"))!.Sessions.Single(s => s.SessionId == sessionId);

    [Fact]
    public async Task A_worker_the_plan_runner_declared_can_report_its_activity()
    {
        // Given a worker session nothing has declared
        // When it reports what it is doing, as a runner-launched worker on 2026-10-26 did
        // Then it is refused: the session has no agent declaration
        await post<Refusal>("/api/agents/s-worker/activity", new ReportActivityRequest("stoat-runner", "running the suites"), 400);

        // When the plan runner declares it on launch, with the request the runner sends (stoat#178)
        await post<Declared>("/api/agents/s-worker/declare", Stoat.Coordination.Runner.WorkerDeclaration.For(
            "stoat-runner", "box", "/code/bobcat-ui-suites-green", "JasperFx/bobcat", "stoat/ui/ui-suites-green",
            "attempt 1 on 'ui-suites-green' of plan 'ui'"), 200);

        // Then the worker's heartbeat renews it
        var renewed = await post<Declared>("/api/agents/s-worker/activity", new ReportActivityRequest("stoat-runner", "running the suites"), 200);
        renewed.Declaration.Activity.ShouldBe("running the suites");
        renewed.Declaration.Live.ShouldBeTrue();
    }

    [Fact]
    public async Task An_agent_on_another_box_declares_itself_over_REST_and_is_on_the_roster_as_declared()
    {
        // When an agent on the build box declares itself
        var declared = await declare("s-remote", "codex");

        // Then the declaration was recorded
        declared.Recorded.ShouldBeTrue();

        // And it is live
        declared.Declaration.Live.ShouldBeTrue();

        // When anyone reads the roster
        var entry = await rosterEntry("s-remote");

        // Then the agent is there, running
        entry.State.ShouldBe(SessionStates.Running);

        // And it says its liveness was only declared
        entry.Provenance.ShouldBe(SessionProvenance.Declared);

        // And it is on its own box's tree
        entry.Tree.ShouldBe("buildbox:/code/stoat");

        // And it carries what it says it is doing
        entry.Declaration!.Activity.ShouldBe("writing tests");
    }

    [Fact]
    public async Task A_second_agent_is_refused_a_live_session_id_and_told_whose_it_is()
    {
        // Given codex has declared s-taken
        await declare("s-taken", "codex");

        // When another agent declares s-taken
        var conflict = await post<Conflict>("/api/agents/s-taken/declare", new DeclareAgentRequest("impostor", "laptop"), 409);

        // Then the refusal names the holder
        conflict.HeldBy.ShouldBe("codex");
    }

    [Fact]
    public async Task Reporting_activity_before_declaring_is_refused_with_what_to_do_instead()
    {
        // When an agent reports activity it never declared
        var refused = await post<Refusal>("/api/agents/s-unknown/activity", new ReportActivityRequest("codex", "anything"), 400);

        // Then it is told to declare first
        refused.Errors.Single().ShouldContain("declare_agent first");
    }

    [Fact]
    public async Task An_unchanged_heartbeat_records_nothing_but_a_new_activity_is_news()
    {
        // Given codex has declared s-beat
        await declare("s-beat", "codex");

        // When it reports again with nothing new
        var heartbeat = await post<Declared>("/api/agents/s-beat/activity", new ReportActivityRequest("codex"), 200);

        // Then nothing was recorded
        heartbeat.Recorded.ShouldBeFalse();

        // When it reports a new activity
        var moved = await post<Declared>("/api/agents/s-beat/activity", new ReportActivityRequest("codex", "running the gate"), 200);

        // Then that was recorded
        moved.Recorded.ShouldBeTrue();

        // And it is what the roster now shows
        moved.Declaration.Activity.ShouldBe("running the gate");
    }

    [Fact]
    public async Task An_agent_that_departs_reads_as_departed_not_as_lapsed()
    {
        // Given codex has declared s-leaving
        await declare("s-leaving", "codex");

        // When it departs
        await post<Declared>("/api/agents/s-leaving/depart", new DepartAgentRequest("codex", "done"), 200);

        // And anyone reads the roster
        var entry = await rosterEntry("s-leaving");

        // Then it is stopped
        entry.State.ShouldBe(SessionStates.Stopped);

        // And it is stopped because it said it was done
        entry.StopCause.ShouldBe(StopCauses.Departed);
    }
}
