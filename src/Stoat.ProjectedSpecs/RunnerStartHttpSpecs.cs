using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;
using Stoat.Coordination.PlanRunners;
using Stoat.Security;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#245 over the wire: the plan page's Start launches a runner on this machine, so 5526, an unauthenticated localhost port any web
/// page in the person's browser can post to, refuses every request that is not Stoat's own page on this machine. The spec host turns
/// runner starts off (<c>Stoat:RunnerStarts</c>), so a request that passes every check is still refused, with the reason, and nothing starts.
/// </summary>
[BobcatFeature("Runner Start Http"), BobcatScenario]
public class RunnerStartHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private const string Own = "http://localhost";

    private HttpClient client() => Host.Server.CreateClient();

    private async Task givenAPlanAsync()
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("outbox", "Outbox", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
    }

    private async Task<(HttpStatusCode Status, JsonNode Body)> start(bool header = true, string? origin = Own, string? forwardedFor = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/plans/outbox/runner-start")
        {
            Content = JsonContent.Create(new RunnerStartRequest("JasperFx/wolverine", "/nowhere/wolverine", null, 2, "--dangerously-skip-permissions", "jeremy"))
        };
        if (header) request.Headers.Add(LocalPersonRequest.Header, "1");
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (forwardedFor is not null) request.Headers.Add("X-Forwarded-For", forwardedFor);

        using var response = await client().SendAsync(request, TestContext.Current.CancellationToken);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!);
    }

    private static string errors(JsonNode body) => string.Join(" | ", body["errors"]!.AsArray().Select(x => x!.GetValue<string>()));

    [Fact]
    public async Task A_post_without_the_pages_header_never_starts_a_runner()
    {
        await givenAPlanAsync();

        var (status, body) = await start(header: false);

        status.ShouldBe(HttpStatusCode.Forbidden);
        errors(body).ShouldContain("lacks the X-Stoat-Person header");
    }

    [Fact]
    public async Task A_post_from_another_origin_never_starts_a_runner()
    {
        await givenAPlanAsync();

        var (status, body) = await start(origin: "https://evil.example");

        status.ShouldBe(HttpStatusCode.Forbidden);
        errors(body).ShouldContain("comes from https://evil.example");
    }

    [Fact]
    public async Task A_post_from_another_machine_never_starts_a_runner()
    {
        await givenAPlanAsync();

        var (status, body) = await start(forwardedFor: "10.0.0.7");

        status.ShouldBe(HttpStatusCode.Forbidden);
        errors(body).ShouldContain("another machine");
    }

    [Fact]
    public async Task A_post_from_stoats_own_page_is_decided_and_refused_with_every_reason()
    {
        await givenAPlanAsync();

        var (status, body) = await start();

        status.ShouldBe(HttpStatusCode.BadRequest);
        errors(body).ShouldContain("this server starts no runners");
        errors(body).ShouldContain("the checkout /nowhere/wolverine does not exist on this machine");
        body["preview"]!["command"]!.GetValue<string>().ShouldContain("run-plan outbox /nowhere/wolverine --watch");
    }

    [Fact]
    public async Task Setting_how_a_runner_starts_needs_stoats_own_page_too()
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/repositories/JasperFx/wolverine/runner-launch")
        {
            Content = JsonContent.Create(new RunnerLaunchRequest("/code/wolverine", null, 2, "--dangerously-skip-permissions", "jeremy"))
        };
        request.Headers.Add("Origin", "https://evil.example");
        request.Headers.Add(LocalPersonRequest.Header, "1");

        using var refused = await client().SendAsync(request, TestContext.Current.CancellationToken);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var own = new HttpRequestMessage(HttpMethod.Put, "/api/repositories/JasperFx/wolverine/runner-launch")
        {
            Content = JsonContent.Create(new RunnerLaunchRequest("/code/wolverine", null, 2, "--dangerously-skip-permissions", "jeremy"))
        };
        own.Headers.Add(LocalPersonRequest.Header, "1");
        using var stored = await client().SendAsync(own, TestContext.Current.CancellationToken);
        stored.StatusCode.ShouldBe(HttpStatusCode.OK);

        await givenAPlanAsync();
        var preview = JsonNode.Parse(await client().GetStringAsync("/api/plans/outbox/runner-start?repository=JasperFx/wolverine", TestContext.Current.CancellationToken))!;
        preview["settings"]!["source"]!.GetValue<string>().ShouldBe("repository");
        preview["settings"]!["checkout"]!.GetValue<string>().ShouldBe("/code/wolverine");
    }
}
