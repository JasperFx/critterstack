using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#65 over REST: a plan authored entirely through the API comes back out as a document, and
/// that document is one the import endpoint takes back without a change. The fidelity rules
/// themselves are pinned in <c>PlanExportTests</c>; this pins the wire.
/// </summary>
[BobcatFeature("Plan Export Http"), BobcatScenario]
public class PlanExportHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private record ImportBody(string Slug, List<ImportedNode> Nodes);
    private record ImportedNode(string Id);

    [Fact]
    public async Task A_plan_built_over_REST_exports_as_a_document_the_import_takes_back_unchanged()
    {
        // Given a plan built entirely over REST, with no file behind it
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("api-only", "Built over REST", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/api-only/nodes");
            x.StatusCodeShouldBe(201);
        });

        // When anyone asks for it as YAML
        var yaml = await Host.GetAsText("/api/plans/api-only/export");

        // Then it is a schema-1 document naming the plan and its node
        yaml.ShouldStartWith("schema: 1\nplan: api-only\ntitle: Built over REST\n");
        yaml.ShouldContain("- id: gate\n    kind: test-run-gate");

        // When the document is PUT straight back
        var result = await Host.Scenario(x =>
        {
            x.Put.Text(yaml).ToUrl("/api/plans/api-only");
            x.StatusCodeShouldBe(200);
        });

        // Then nothing changed — the plan is answered, not created again
        (await result.ReadAsJsonAsync<ImportBody>())!.Nodes.Single().Id.ShouldBe("gate");
        var history = await Host.GetAsJson<List<object>>("/api/plans/api-only/history");
        history!.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_plan_with_non_ASCII_text_exports_whole()
    {
        // Given a plan whose title, node title and brief carry characters of more than one UTF-8 byte (stoat#184)
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("accents", "Café — déjà vu → encore", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec
            {
                Id = "gate", Kind = "test-run-gate", Title = "Naïve → résumé", Brief = "Pin François’s — fix", DependsOn = []
            }, "spec")).ToUrl("/api/plans/accents/nodes");
            x.StatusCodeShouldBe(201);
        });

        // When anyone asks for it as YAML
        var yaml = await Host.GetAsText("/api/plans/accents/export");

        // Then the whole document arrives and reads back
        var document = PlanParser.Parse(yaml).Document!;
        document.Title.ShouldBe("Café — déjà vu → encore");
        document.FindNode("gate")!.Title.ShouldBe("Naïve → résumé");
        document.FindNode("gate")!.Brief.ShouldBe("Pin François’s — fix");
    }

    [Fact]
    public async Task Exporting_a_plan_that_is_not_here_is_a_404()
    {
        // When anyone asks for a plan that was never created
        // Then there is nothing to export
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/plans/nowhere/export");
            x.StatusCodeShouldBe(404);
        });
    }
}
