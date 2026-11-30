using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#19 — the coordination work loop over REST alone. The finding: an agent session that
/// can reach the HTTP API but has no MCP client could author and observe plans yet not claim,
/// report, or release — so the plan's ready nodes were worked UNCLAIMED and the board lied by
/// omission. These specs drive the new twins end to end through Alba against the booted host:
/// same commands, same handlers, same lease semantics as the tools.
/// </summary>
/// <remarks>
/// In code, not Gherkin: the subject is HTTP status-code and body shape, which the shipped
/// command/event grammar does not speak. No slice binding — the ClaimNode / ReportNode /
/// ReleaseNode slices are already specified by NodeClaimSpecs, and these
/// scenarios exercise the transport in front of them.
/// </remarks>
[BobcatFeature("Work Loop Http"), BobcatScenario]
public class WorkLoopHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // Deserialization targets, deliberately local: these pin the WIRE, not the server types.
    private record ReadyNode(string Id, string Plan, bool Ready, string? ClaimedBy);
    private record ReadyBody(List<ReadyNode> Ready);
    private record ClaimBody(bool Claimed, DateTimeOffset ExpiresAt, string? ReadyWarning);
    private record ConflictBody(bool Claimed, string HeldBy, DateTimeOffset HeldUntil);
    private record ReportBody(bool Reported, DateTimeOffset ExpiresAt);
    private record ReleaseBody(bool Released);

    /// <summary>A plan with one gate node, authored over REST like everything else here. A
    /// gate with no observed run derives "unknown", which IS ready — if Bobcat is not
    /// answering, launching a suite is the action.</summary>
    private async Task planWithGate(string slug)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(slug, "Work loop", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });

        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl($"/api/plans/{slug}/nodes");
            x.StatusCodeShouldBe(201);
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
    public async Task Ready_work_is_served_over_REST_across_plans_with_the_home_plan_named()
    {
        // Given a plan with one ready gate node
        await planWithGate("loop");

        // When an MCP-less agent asks GET /api/plans/ready
        var ready = await Host.GetAsJson<ReadyBody>("/api/plans/ready");

        // Then the gate node is listed
        ready!.Ready.Single().Id.ShouldBe("gate");

        // And its home plan rides along — the cross-plan answer
        ready.Ready.Single().Plan.ShouldBe("loop");

        // And nobody holds it yet
        ready.Ready.Single().ClaimedBy.ShouldBeNull();
    }

    [Fact]
    public async Task A_claim_over_REST_takes_the_lease_and_a_second_agent_is_told_who_holds_it()
    {
        // Given a plan with one ready gate node
        await planWithGate("contested");

        // When agent-a claims the node over REST
        var claim = await post<ClaimBody>("/api/plans/contested/nodes/gate/claim", new ClaimNodeRequest("agent-a"), 200);

        // And agent-b tries the same node
        var conflict = await post<ConflictBody>("/api/plans/contested/nodes/gate/claim", new ClaimNodeRequest("agent-b"), 409);

        // Then the claim was granted with a live lease
        claim.Claimed.ShouldBeTrue();

        // And the refusal names the holder — the agent can pick other work
        conflict.HeldBy.ShouldBe("agent-a");

        // When anyone asks for ready work again
        var board = await Host.GetAsJson<ReadyBody>("/api/plans/ready");

        // Then the board shows who is on it
        board!.Ready.Single().ClaimedBy.ShouldBe("agent-a");
    }

    [Fact]
    public async Task Reporting_renews_the_lease_and_releasing_frees_the_node_holder_only_both()
    {
        // Given a plan whose gate node agent-a has claimed over REST
        await planWithGate("held");
        await post<ClaimBody>("/api/plans/held/nodes/gate/claim", new ClaimNodeRequest("agent-a"), 200);

        // When agent-a reports progress
        var report = await post<ReportBody>("/api/plans/held/nodes/gate/report",
            new ReportNodeRequest("agent-a", "suite is running"), 200);

        // And an agent that holds nothing tries to report
        await Host.Scenario(x =>
        {
            x.Post.Json(new ReportNodeRequest("impostor", "mine now")).ToUrl("/api/plans/held/nodes/gate/report");
            x.StatusCodeShouldBe(409);
        });

        // And agent-a releases the node
        var release = await post<ReleaseBody>("/api/plans/held/nodes/gate/release", new ReleaseNodeRequest("agent-a"), 200);

        // And releasing again finds nothing to release
        await Host.Scenario(x =>
        {
            x.Post.Json(new ReleaseNodeRequest("agent-a")).ToUrl("/api/plans/held/nodes/gate/release");
            x.StatusCodeShouldBe(409);
        });

        // Then the report was recorded and the lease renewed
        report.Reported.ShouldBeTrue();

        // And the release freed the node
        release.Released.ShouldBeTrue();

        // When ready work is asked for after the release
        var board = await Host.GetAsJson<ReadyBody>("/api/plans/ready");

        // Then the node is unclaimed again
        board!.Ready.Single().ClaimedBy.ShouldBeNull();
    }

    private record LinkedReportBody(bool Reported, bool? PrLinked, List<string>? PrErrors);
    private record TimelineLine(string? Node, string Summary, string? By);

    [Fact]
    public async Task A_report_over_REST_links_the_pr_its_holder_opened_to_the_issue_node()
    {
        // Given an issue node agent-a has claimed over REST (stoat#265)
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("linked", "Linked PRs", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "tfm", Kind = "issue", Repo = "JasperFx/wolverine", Issue = 5470, DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/linked/nodes");
            x.StatusCodeShouldBe(201);
        });
        await post<ClaimBody>("/api/plans/linked/nodes/tfm/claim", new ClaimNodeRequest("agent-a"), 200);

        // When it reports the PR it opened, whose body only says "Part of #5470"
        var linked = await post<LinkedReportBody>("/api/plans/linked/nodes/tfm/report", new ReportNodeRequest("agent-a", "PR open", Pr: 5475), 200);

        // And a PR in another repository through the runner's own route
        var refused = await Host.Scenario(x =>
        {
            x.Post.Json(new LinkPrRequest(12, "JasperFx/marten")).ToUrl("/api/plans/linked/nodes/tfm/linked-pr");
            x.StatusCodeShouldBe(400);
        });

        // Then the PR is linked to the node, in its own repository, by the holder
        linked.Reported.ShouldBeTrue();
        linked.PrLinked.ShouldBe(true);
        var timeline = await Host.GetAsJson<List<TimelineLine>>("/api/plans/linked/timeline");
        timeline!.ShouldContain(x => x.Node == "tfm" && x.Summary == "PR JasperFx/wolverine#5475 linked" && x.By == "agent-a");

        // And the other repository's PR is not
        (await refused.ReadAsTextAsync()).ShouldContain("node's repository");
    }
}
