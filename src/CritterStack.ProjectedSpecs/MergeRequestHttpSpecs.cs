using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Merging;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Merge-when-green over REST (critterstack#39): a supervisor asks critterstack to merge a node's PR once it is green, for a node a person
/// set to merge-on-green, and takes the request back. The merge itself is the service's, tested in <c>MergeWhenGreenTests</c>; the spec
/// host runs no service, so nothing here merges anything.
/// </summary>
[BobcatFeature("Merge Request Http"), BobcatScenario]
public class MergeRequestHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private record Answer(bool Recorded, MergeRequestView? MergeRequest);

    private async Task seed(string plan)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(plan, "Merges", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "fix", Kind = "issue", Repo = "JasperFx/wolverine", Issue = 5069, DependsOn = [] }, "spec"))
                .ToUrl($"/api/plans/{plan}/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    [Fact]
    public async Task A_node_under_manual_review_is_never_merged_on_request()
    {
        // Given a node under manual review, the default
        await seed("manual");

        // When an agent asks critterstack to merge it once green
        // Then it is refused: a person merges it
        await Host.Scenario(x =>
        {
            x.Post.Json(new MergeRequestBody("lead", "s-1")).ToUrl("/api/plans/manual/nodes/fix/merge-request");
            x.StatusCodeShouldBe(400);
            x.ContentShouldContain("not set to merge-on-green");
        });
    }

    [Fact]
    public async Task A_merge_on_green_node_takes_a_request_and_its_withdrawal()
    {
        // Given a node a person set to merge-on-green
        await seed("green");
        await Host.Scenario(x =>
        {
            x.Post.Json(new NodeMergePolicyRequest("merge-on-green", "jeremy")).ToUrl("/api/plans/green/nodes/fix/merge");
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // When an agent asks critterstack to merge it once green
        var asked = await Host.Scenario(x =>
        {
            x.Post.Json(new MergeRequestBody("lead", "s-1")).ToUrl("/api/plans/green/nodes/fix/merge-request");
            x.StatusCodeShouldBe(200);
        });

        // Then the request waits, saying for what
        var answer = asked.ReadAsJson<Answer>()!;
        answer.Recorded.ShouldBeTrue();
        answer.MergeRequest!.State.ShouldBe(MergeRequestStates.Waiting);
        answer.MergeRequest.By.ShouldBe("lead");
        answer.MergeRequest.Why.ShouldBe("no open PR yet");

        // And taken back, it is withdrawn
        var withdrawn = await Host.Scenario(x =>
        {
            x.Delete.Url("/api/plans/green/nodes/fix/merge-request?by=jeremy");
            NoBody(x);
            x.StatusCodeShouldBe(200);
        });
        withdrawn.ReadAsJson<Answer>()!.MergeRequest!.State.ShouldBe(MergeRequestStates.Withdrawn);
    }
}
