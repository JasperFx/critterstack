using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Reviews;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>End to end: a review's finding is accepted into a fix node, and the review is done when the fix is.</summary>
[BobcatFeature("Review Node Http"), BobcatScenario]
public class ReviewNodeHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task<JsonNode> nodeAsync(string id)
        => JsonNode.Parse(await Host.GetAsText("/api/plans/reviewed/status"))!["nodes"]!.AsArray().Single(x => x!["id"]!.GetValue<string>() == id)!;

    [Fact]
    public async Task An_accepted_finding_becomes_a_fix_node_the_review_waits_on_and_a_rejected_one_does_not()
    {
        // Given a plan whose review sits before its PR, claimed by an agent that submits two findings
        await Host.Scenario(x =>
        {
            x.Put.Text("schema: 1\nplan: reviewed\nnodes:\n  - id: green\n    kind: test-run-gate\n  - id: review\n    kind: review\n    depends_on: [green]\n  - id: pr\n    kind: test-run-gate\n    depends_on: [review]\n")
                .ToUrl("/api/plans/reviewed");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("claude")).ToUrl("/api/plans/reviewed/nodes/review/claim");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new SubmitReviewRequest("claude", [
                new ReviewFindingSpec("Inline send only queues", "Send inline and await the flush."),
                new ReviewFindingSpec("Rename a variable", "Taste.")])).ToUrl("/api/plans/reviewed/nodes/review/review");
            x.StatusCodeShouldBe(200);
        });

        // When a person accepts the first, renaming its fix node, and rejects the second
        await Host.Scenario(x =>
        {
            x.Post.Json(new AcceptFindingRequest(new NodeSpec { Id = "inline-send" }, "jeremy")).ToUrl("/api/plans/reviewed/nodes/review/findings/f1/accept");
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new RejectFindingRequest("matter of taste", "jeremy")).ToUrl("/api/plans/reviewed/nodes/review/findings/f2/reject");
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // Then the fix node is in the plan with the finding's brief, the review depends on it and is fixing, and the PR waits
        var fix = await nodeAsync("inline-send");
        fix["title"]!.GetValue<string>().ShouldBe("Inline send only queues");
        var review = await nodeAsync("review");
        review["status"]!.GetValue<string>().ShouldBe("fixing");
        review["dependsOn"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldContain("inline-send");
        (await nodeAsync("pr"))["ready"]!.GetValue<bool>().ShouldBeFalse();

        // When the fix is proven green
        (await GateExec.RunAsync(new GateExec.Options("reviewed", "inline-send", null, "http://unused", ["/bin/sh", "-c", "exit 0"]),
            Host.Server.CreateClient(), OutsideAnyCheckout, TextWriter.Null, TextWriter.Null)).ShouldBe(0);

        // Then the review is done, saying how, and its finding cannot be decided twice
        var done = await nodeAsync("review");
        done["status"]!.GetValue<string>().ShouldBe("done");
        done["detail"]!.GetValue<string>().ShouldBe("1 finding accepted and fixed, 1 rejected");
        await Host.Scenario(x =>
        {
            x.Post.Json(new RejectFindingRequest("changed my mind", "jeremy")).ToUrl("/api/plans/reviewed/nodes/review/findings/f1/reject");
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(400);
        });
    }
}
