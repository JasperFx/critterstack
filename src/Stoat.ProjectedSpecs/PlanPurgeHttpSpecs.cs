using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#96 over REST: the purge route's answers, and the archived list the plans page reads.
/// What a purge deletes, and what stops it coming back, is pinned in <c>PlanPurgeTests</c>; this
/// pins the wire, status code by status code.
/// </summary>
[BobcatFeature("Plan Purge Http"), BobcatScenario]
public class PlanPurgeHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private record Purged(string Slug, string ExportPath, int StreamsDeleted, string Yaml);
    private record Archived(string Slug, string Title, int Nodes, string ArchivedBy);

    private async Task givenAPlanAsync(string slug, bool archived)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest(slug, $"Plan {slug}", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl($"/api/plans/{slug}/nodes");
            x.StatusCodeShouldBe(201);
        });

        if (archived)
        {
            await Host.Scenario(x =>
            {
                x.Delete.Url($"/api/plans/{slug}?by=spec");
                x.StatusCodeShouldBe(200);
            });
        }
    }

    [Fact]
    public async Task An_archived_plan_is_listed_and_purged_with_its_yaml_written_first()
    {
        // Given an archived plan
        await givenAPlanAsync("old-epic", archived: true);

        // Then the plans page lists it among the archived
        var archived = await Host.GetAsJson<List<Archived>>("/api/plans/archived");
        archived!.Single().ShouldBe(new Archived("old-epic", "Plan old-epic", 1, "spec"));

        // When a person purges it, typing its slug again
        var result = await Host.Scenario(x =>
        {
            x.Post.Json(new PurgePlanRequest("old-epic", "spec")).ToUrl("/api/plans/old-epic/purge");
            x.StatusCodeShouldBe(200);
        });

        // Then its YAML was written out first, and it is gone
        var purged = (await result.ReadAsJsonAsync<Purged>())!;
        purged.Yaml.ShouldStartWith("schema: 1\nplan: old-epic\n");
        File.Exists(purged.ExportPath).ShouldBeTrue();
        purged.ExportPath.ShouldNotStartWith(Stoat.Hosting.CritterStackHome.Folder(userHome: Stoat.Hosting.CritterStackHome.UserHome));
        purged.ExportPath.ShouldNotStartWith(Stoat.Hosting.CritterStackHome.EarlierFolder(Stoat.Hosting.CritterStackHome.UserHome));
        (await Host.GetAsJson<List<Archived>>("/api/plans/archived"))!.ShouldBeEmpty();

        // And purging it again finds nothing
        await Host.Scenario(x =>
        {
            x.Post.Json(new PurgePlanRequest("old-epic", "spec")).ToUrl("/api/plans/old-epic/purge");
            x.StatusCodeShouldBe(404);
        });
    }

    [Fact]
    public async Task A_purge_without_the_slug_typed_again_is_a_400_and_deletes_nothing()
    {
        // Given an archived plan
        await givenAPlanAsync("old-epic", archived: true);

        // When the confirmation does not match
        await Host.Scenario(x =>
        {
            x.Post.Json(new PurgePlanRequest("old-epi", "spec")).ToUrl("/api/plans/old-epic/purge");
            x.StatusCodeShouldBe(400);
        });

        // Then the plan is still archived, history and all
        (await Host.GetAsJson<List<Archived>>("/api/plans/archived"))!.Single().Slug.ShouldBe("old-epic");
    }

    [Fact]
    public async Task Purging_an_active_plan_is_a_409_and_it_stays_active()
    {
        // Given an active plan
        await givenAPlanAsync("live-epic", archived: false);

        // When anyone asks to purge it
        await Host.Scenario(x =>
        {
            x.Post.Json(new PurgePlanRequest("live-epic", "spec")).ToUrl("/api/plans/live-epic/purge");
            x.StatusCodeShouldBe(409);
        });

        // Then it is still there
        await Host.Scenario(x =>
        {
            x.Get.Url("/api/plans/live-epic");
            x.StatusCodeShouldBe(200);
        });
    }
}
