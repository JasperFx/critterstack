using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// One error body for every refusal (critterstack#90) and query values bound, never read by hand (critterstack#89), on the wire: a
/// refusal of critterstack's own, Wolverine's 400 for a query value or a body it cannot read and its 404 for a missing resource are
/// each a ProblemDetails whose <c>errors</c> lists the reasons, so a client reads one shape.
/// </summary>
[BobcatFeature("Refusal Http"), BobcatScenario]
public class RefusalHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // Deserialization target, deliberately local: this pins the WIRE.
    private record Problem(string? Title, int? Status, string? Detail, List<string>? Errors, int? V);

    private async Task<Problem> refused(Action<Scenario> send, int status)
    {
        var result = await Host.Scenario(x =>
        {
            send(x);
            x.StatusCodeShouldBe(status);
        });
        result.Context.Response.ContentType.ShouldStartWith("application/problem+json");
        return (await result.ReadAsJsonAsync<Problem>())!;
    }

    [Fact]
    public async Task a_refusal_of_critterstacks_own_is_a_problem_with_its_reasons_in_errors()
    {
        var problem = await refused(x => x.Get.Url("/api/plans/ready?plan=nowhere"), 404);

        problem.Status.ShouldBe(404);
        problem.Errors.ShouldBe(["no valid plan 'nowhere'"]);
        problem.Detail.ShouldBe("no valid plan 'nowhere'");
    }

    [Fact]
    public async Task a_query_value_that_does_not_parse_is_a_400_never_a_silent_default()
    {
        // Each of these ran with a default before: int.TryParse and bool.TryParse said nothing about '?wait=soon'.
        foreach (var url in new[] { "/api/events?wait=soon", "/api/events?max=lots", "/api/memories?archived=maybe", "/api/memories?page=two",
                     "/api/memories/search?q=x&limit=all", "/api/voice/browser/messages?after=then" })
        {
            var problem = await refused(x => x.Get.Url(url), 400);
            problem.Errors.ShouldNotBeNull().ShouldNotBeEmpty($"{url}: Wolverine's own 400 carries errors too");
        }
    }

    [Fact]
    public async Task a_body_that_is_not_json_is_a_400_with_errors()
    {
        var problem = await refused(x =>
        {
            x.Post.Url("/api/plans/nowhere/nodes/none/claim");
            x.Body.TextIs("{ not json");
            x.ConfigureHttpContext(c => c.Request.ContentType = "application/json");
        }, 400);

        problem.Errors.ShouldNotBeNull().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task a_missing_resource_is_a_404_with_errors()
    {
        var problem = await refused(x => x.Get.Url("/api/plans/nowhere"), 404);
        problem.Errors.ShouldNotBeNull().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task a_progress_refusal_keeps_its_contract_version_beside_errors()
    {
        var problem = await refused(x => x.Get.Url("/api/progress/never-started"), 404);
        problem.V.ShouldBe(1);
        problem.Errors.ShouldBe(["no progress 'never-started'"]);
    }

    [Fact]
    public async Task a_cursor_that_is_not_one_is_a_problem_too()
    {
        var problem = await refused(x => x.Get.Url("/api/events?since=not-a-cursor"), 400);
        problem.Errors.ShouldHaveSingleItem().ShouldContain("is not a cursor");

        // The Server-Sent Events stream refuses it the same way, before the stream starts
        var streamed = await refused(x => x.Get.Url("/api/events/stream?since=not-a-cursor"), 400);
        streamed.Errors.ShouldHaveSingleItem().ShouldContain("is not a cursor");
    }
}
