using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;

namespace CritterStack.ProjectedSpecs;

/// <summary>Over REST: a person's note on a plan or a node, shown and moving nothing.</summary>
[BobcatFeature("Plan Notes Http"), BobcatScenario]
public class PlanNoteHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    [Fact]
    public async Task A_person_notes_a_node_and_the_plan_and_the_node_shows_the_note_without_changing_status()
    {
        // Given a plan with a gate
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("noted", "Noted", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "green", Kind = "test-run-gate", DependsOn = [] }, "spec")).ToUrl("/api/plans/noted/nodes");
            x.StatusCodeShouldBe(201);
        });
        var before = JsonNode.Parse(await Host.GetAsText("/api/plans/noted/status"))!["nodes"]!.AsArray().Single()!;

        // When a person notes the node, and the plan, and tries a node that is not there
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNoteRequest("Ran it by hand on the release box: green.", null, "jeremy")).ToUrl("/api/plans/noted/nodes/green/notes");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNoteRequest("Waiting on the RavenDB release.", null, "jeremy")).ToUrl("/api/plans/noted/notes");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNoteRequest("Nothing to say it about.", null, "jeremy")).ToUrl("/api/plans/noted/nodes/ghost/notes");
            x.StatusCodeShouldBe(400);
        });

        // Then the node carries the note as the person's, and its status is what it was
        var after = JsonNode.Parse(await Host.GetAsText("/api/plans/noted/status"))!["nodes"]!.AsArray().Single()!;
        after["personNote"]!["text"]!.GetValue<string>().ShouldBe("Ran it by hand on the release box: green.");
        after["personNote"]!["by"]!.GetValue<string>().ShouldBe("jeremy");
        after["status"]!.GetValue<string>().ShouldBe(before["status"]!.GetValue<string>());
        after["ready"]!.GetValue<bool>().ShouldBe(before["ready"]!.GetValue<bool>());
    }
}
