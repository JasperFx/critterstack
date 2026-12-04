using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;

namespace CritterStack.ProjectedSpecs;

/// <summary>Over REST: one node zoomed in, and its GitHub text read on demand.</summary>
[BobcatFeature("Node Detail Http"), BobcatScenario]
public class NodeDetailHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    [Fact]
    public async Task A_node_is_read_whole_with_its_neighbours_and_a_missing_one_is_a_404()
    {
        // Given a plan of a fix and the gate that waits on it
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("zoomed", "Zoomed", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "build", Kind = "test-run-gate", DependsOn = [] }, "spec")).ToUrl("/api/plans/zoomed/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "green", Kind = "test-run-gate", DependsOn = ["build"] }, "spec")).ToUrl("/api/plans/zoomed/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNoteRequest("Ran it by hand: red.", null, "jeremy")).ToUrl("/api/plans/zoomed/nodes/green/notes");
            x.StatusCodeShouldBe(200);
        });

        // When a person zooms into the gate
        var green = JsonNode.Parse(await Host.GetAsText("/api/plans/zoomed/nodes/green"))!;

        // Then it carries its card, why it waits, its neighbour and the note
        green["node"]!["id"]!.GetValue<string>().ShouldBe("green");
        green["readiness"]!.GetValue<string>().ShouldBe("waiting on `build`");
        green["dependsOn"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe("build");
        green["notes"]!.AsArray().Single()!["text"]!.GetValue<string>().ShouldBe("Ran it by hand: red.");
        var build = JsonNode.Parse(await Host.GetAsText("/api/plans/zoomed/nodes/build"))!;
        build["unblocks"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe("green");

        // And a gate has no GitHub text, which the github read says rather than failing
        var text = JsonNode.Parse(await Host.GetAsText("/api/plans/zoomed/nodes/green/github"))!;
        text["unavailable"]!.GetValue<string>().ShouldContain("has no issue or pull request");

        // And a node that is not there is a 404, on both reads
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/plans/zoomed/nodes/ghost");
            x.StatusCodeShouldBe(404);
        });
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/plans/zoomed/nodes/ghost/github");
            x.StatusCodeShouldBe(404);
        });
    }
}
