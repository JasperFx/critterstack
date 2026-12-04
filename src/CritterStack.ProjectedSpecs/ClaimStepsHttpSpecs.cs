using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Claims;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Over REST alone: an agent that claimed a node says the steps it means to take, reports
/// them as it goes, and the roster and the node's detail show what is and is not complete. The rules — holder-only, no
/// status ever moved by a checklist, a fresh claim starts empty — are pinned in
/// <c>ClaimStepsHandlerTests</c>; this pins the wire.
/// </summary>
[BobcatFeature("Claim Steps Http"), BobcatScenario]
public class ClaimStepsHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private record StepWire(string Id, string State);
    private record StepsBody(bool Recorded, List<StepWire> Steps);
    private record RosterClaim(string Node, List<StepWire>? Steps);
    private record RosterBody(List<RosterClaim> UnlinkedClaims);

    private async Task claimedGate(string slug)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(slug, "Steps", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl($"/api/plans/{slug}/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("agent-a")).ToUrl($"/api/plans/{slug}/nodes/gate/claim");
            x.StatusCodeShouldBe(200);
        });
    }

    private async Task<T> post<T>(string url, object body, int status)
    {
        var result = await Host.Scenario(x =>
        {
            x.Post.Json(body).ToUrl(url);
            x.StatusCodeShouldBe(status);
        });
        return (await result.ReadAsJsonAsync<T>())!;
    }

    [Fact]
    public async Task An_agent_declares_its_steps_over_REST_reports_one_done_and_the_roster_shows_the_checklist()
    {
        // Given agent-a has claimed a gate node over REST
        await claimedGate("stepped");

        // When it declares the steps it means to take
        var declared = await post<StepsBody>("/api/plans/stepped/nodes/gate/steps",
            new DeclareNodeStepsRequest("agent-a",
                [new ClaimStepSpec("run", "Run the suite", RunTag: "stepped/gate"), new ClaimStepSpec("triage", "Triage failures")]),
            200);

        // Then both steps start pending
        string.Join(",", declared.Steps.Select(s => s.State)).ShouldBe("pending,pending");

        // When it reports the first step done
        var reported = await post<StepsBody>("/api/plans/stepped/nodes/gate/steps/run", new ReportNodeStepRequest("agent-a", "done"), 200);

        // Then that was recorded
        reported.Recorded.ShouldBeTrue();

        // agent-a declared no session and no session on this box matches, so its claim is unlinked —
        // and an unlinked claim still carries its checklist.

        // When anyone reads the roster
        var roster = await Host.GetAsJson<RosterBody>("/api/agents");

        // Then the claim's checklist reads done, pending
        string.Join(",", roster!.UnlinkedClaims.Single(c => c.Node == "gate").Steps!.Select(s => s.State)).ShouldBe("done,pending");
    }

    [Fact]
    public async Task Only_the_agent_holding_the_node_may_declare_its_steps()
    {
        // Given agent-a has claimed a gate node over REST
        await claimedGate("held-steps");

        // When agent-b declares steps on it
        // Then it is refused as not the holder
        await Host.Scenario(x =>
        {
            x.Post.Json(new DeclareNodeStepsRequest("agent-b", [new ClaimStepSpec("mine", "Mine now")]))
                .ToUrl("/api/plans/held-steps/nodes/gate/steps");
            x.StatusCodeShouldBe(409);
        });
    }
}
