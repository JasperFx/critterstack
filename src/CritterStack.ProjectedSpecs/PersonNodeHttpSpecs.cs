using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>Over HTTP: the work loop's routes are what an agent actually reaches.</summary>
[BobcatFeature("Person Node Http"), BobcatScenario]
public class PersonNodeHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task seed()
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("reviews", "Reviews", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "record-demo", Kind = "person", Title = "Record the demo", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/reviews/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    [Fact]
    public async Task An_agent_can_never_claim_a_node_a_person_does()
    {
        // Given a node only a person does
        await seed();

        // When an agent tries to claim it
        var refused = await Host.Scenario(x =>
        {
            x.Post.Json(new { agent = "worker" }).ToUrl("/api/plans/reviews/nodes/record-demo/claim");
            x.StatusCodeShouldBe(400);
        });

        // Then it is told why, and the node is not on the ready list agents read
        (await refused.ReadAsTextAsync()).ShouldContain("a person's");
        (await Host.GetAsText("/api/plans/ready")).ShouldNotContain("record-demo");
    }

    [Fact]
    public async Task A_person_marks_their_node_done()
    {
        await seed();

        await Host.Scenario(x =>
        {
            x.Post.Json(new { by = "jeremy" }).ToUrl("/api/plans/reviews/nodes/record-demo/done");
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        (await Host.GetAsText("/api/plans/reviews/status")).ShouldContain("marked done by jeremy");
    }
}
