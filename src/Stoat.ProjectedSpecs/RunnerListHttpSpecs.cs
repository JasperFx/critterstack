using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#77's people's view: <c>GET /api/runners</c>, every resident runner Stoat knows and its recent
/// commands, each command linked to the run it caused. The wire a runner speaks is pinned in
/// <c>RunnerWireHttpSpecs</c>; these specs pin the list a person reads.
/// </summary>
[BobcatFeature("Runner List Http"), BobcatScenario]
public class RunnerListHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // The registry is in memory and outlives the store reset, so each test is its own checkout and
    // only ever looks at its own runners in the list.
    private readonly string _checkout = $"/code/runner-list-{Guid.NewGuid():N}";

    private HttpClient client() => Host.Server.CreateClient();

    private async Task register(string runnerId, string suite = "Calculator.Specs")
    {
        var content = new StringContent(JsonSerializer.Serialize(new
        {
            specversion = "1.0",
            id = Guid.NewGuid().ToString(),
            source = $"bobcat/runner/{runnerId}",
            type = "bobcat.runner.registered",
            data = new
            {
                runnerId, repository = _checkout, branch = "main", suite, lane = "gherkin",
                specs = new[] { "Calculator/adds", "Calculator/divides" }
            }
        }), Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/cloudevents+json");
        (await client().PostAsync("/api/runners/events", content)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    private async Task<List<JsonNode>> listedFromThisCheckout()
    {
        var response = await client().GetAsync("/api/runners");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray()
            .Where(x => x!["repository"]!.GetValue<string>() == _checkout)
            .Select(x => x!)
            .ToList();
    }

    [Fact]
    public async Task A_registered_runner_is_listed_with_its_suite_and_branch_and_as_not_connected_until_it_listens()
    {
        // Given a runner that registered and has not opened its command stream
        var runnerId = $"r-{Guid.NewGuid():N}";
        await register(runnerId);

        // When a person lists the runners
        var runner = (await listedFromThisCheckout()).ShouldHaveSingleItem();

        // Then it is there, as it registered
        runner["runnerId"]!.GetValue<string>().ShouldBe(runnerId);
        runner["suite"]!.GetValue<string>().ShouldBe("Calculator.Specs");
        runner["branch"]!.GetValue<string>().ShouldBe("main");
        runner["specs"]!.GetValue<int>().ShouldBe(2);

        // And it is not connected: an open stream IS a live runner, and it has none
        runner["connected"]!.GetValue<bool>().ShouldBeFalse();

        // And it has been asked for nothing
        runner["commands"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_runner_restarted_under_a_new_id_is_listed_once_and_keeps_the_command_queued_for_it()
    {
        // Given a runner that was asked to run a spec while it was not listening
        var before = $"r-{Guid.NewGuid():N}";
        await register(before);
        var queued = JsonNode.Parse(await (await client().PostAsJsonAsync($"/api/runners/{before}/commands",
            new { specs = new[] { "Calculator/adds" } })).Content.ReadAsStringAsync())!;
        var commandId = queued["commandId"]!.GetValue<string>();

        // When it comes back from the same checkout and suite under a fresh id
        var after = $"r-{Guid.NewGuid():N}";
        await register(after);

        // Then the list shows the new runner only, not a dead one beside it
        var runner = (await listedFromThisCheckout()).ShouldHaveSingleItem();
        runner["runnerId"]!.GetValue<string>().ShouldBe(after);

        // And the command waits for it, still queued, with no run yet
        var command = runner["commands"]!.AsArray().ShouldHaveSingleItem()!;
        command["commandId"]!.GetValue<string>().ShouldBe(commandId);
        command["state"]!.GetValue<string>().ShouldBe("queued");
        command["runId"].ShouldBeNull();
    }

    [Fact]
    public async Task A_command_in_the_list_links_to_the_run_whose_run_started_names_it()
    {
        // Given a runner with a command queued for it
        var runnerId = $"r-{Guid.NewGuid():N}";
        await register(runnerId);
        var queued = JsonNode.Parse(await (await client().PostAsJsonAsync($"/api/runners/{runnerId}/commands",
            new { specs = new[] { "Calculator/divides" } })).Content.ReadAsStringAsync())!;
        var commandId = queued["commandId"]!.GetValue<string>();

        // When a run starts naming that command
        var runId = Guid.NewGuid();
        (await client().PostAsJsonAsync("/api/ingest", new
        {
            events = new object[]
            {
                new { type = "run_started", runId, suite = "Calculator.Specs", repository = _checkout, branch = "main",
                      mode = "in-process", startedAt = DateTimeOffset.UtcNow, totalScenarios = 1, command = commandId }
            }
        })).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the list links the command to that run
        var command = (await listedFromThisCheckout()).ShouldHaveSingleItem()["commands"]!.AsArray().ShouldHaveSingleItem()!;
        command["runId"]!.GetValue<string>().ShouldBe(runId.ToString());
    }
}
