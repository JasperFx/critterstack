using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;

namespace CritterStack.ProjectedSpecs;

/// <summary>Over REST: the holder asks, a person answers, and the node shows the question meanwhile.</summary>
[BobcatFeature("Claim Questions Http"), BobcatScenario]
public class ClaimQuestionHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task<JsonNode> nodeAsync()
        => JsonNode.Parse(await Host.GetAsText("/api/plans/asked/status"))!["nodes"]!.AsArray().Single()!;

    [Fact]
    public async Task The_holder_asks_a_person_answers_and_only_the_holder_can_ask()
    {
        // Given a gate an agent has claimed
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("asked", "Asked", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec")).ToUrl("/api/plans/asked/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("claude")).ToUrl("/api/plans/asked/nodes/gate/claim");
            x.StatusCodeShouldBe(200);
        });

        // When another agent asks, and then the holder does
        await Host.Scenario(x =>
        {
            x.Post.Json(new AskPersonRequest("gemini", "Mine?")).ToUrl("/api/plans/asked/nodes/gate/questions");
            x.StatusCodeShouldBe(409);
        });
        var asked = await Host.Scenario(x =>
        {
            x.Post.Json(new AskPersonRequest("claude", "5 minutes or 15?", ["5", "15"])).ToUrl("/api/plans/asked/nodes/gate/questions");
            x.StatusCodeShouldBe(200);
        });
        var id = JsonNode.Parse(await asked.ReadAsTextAsync())!["question"]!["id"]!.GetValue<string>();

        // Then the node shows it; and once a person answers, it does not
        (await nodeAsync())["question"]!["text"]!.GetValue<string>().ShouldBe("5 minutes or 15?");
        await Host.Scenario(x =>
        {
            x.Post.Json(new AnswerQuestionRequest("15", "jeremy")).ToUrl($"/api/plans/asked/nodes/gate/questions/{id}/answer");
            x.StatusCodeShouldBe(200);
        });
        (await nodeAsync())["question"].ShouldBeNull();
    }
}
