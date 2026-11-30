using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Console.Repositories;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#77 over the wire: a resident runner registers with a CloudEvent, listens on its
/// server-sent-events stream, acknowledges what it is sent, and its run is linked back to the
/// command that caused it. Everything is plain JSON written by hand, exactly as a dependency-free
/// Bobcat would write it (JasperFx/bobcat#390).
/// </summary>
[BobcatFeature("Runner Wire Http"), BobcatScenario]
public class RunnerWireHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static readonly string[] Specs = ["Calculator/adds", "Calculator/divides", "Wallet/credits"];

    // The registry lives in memory, outside the store the host resets between tests, so each test
    // is its own runner in its own checkout — or one test's unacknowledged commands arrive on the
    // next one's stream. The checkout matters as much as the id: a new registration from the same
    // checkout and suite takes over a disconnected runner's queue, which is the restart rule.
    private readonly string _runnerId = $"r-{Guid.NewGuid():N}";
    private readonly string _checkout = $"/code/somewhere-{Guid.NewGuid():N}";

    private HttpClient client() => Host.Server.CreateClient();

    private static string cloudEvent(string type, object data, Guid? id = null) => JsonSerializer.Serialize(new
    {
        specversion = "1.0",
        id = (id ?? Guid.NewGuid()).ToString(),
        source = "bobcat/runner/r-1",
        type,
        data
    });

    private async Task<HttpResponseMessage> postEvent(string json)
    {
        var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/cloudevents+json");
        return await client().PostAsync("/api/runners/events", content);
    }

    private async Task register(string? repository = null, string lane = "gherkin", params string[] modes)
        => (await postEvent(cloudEvent("bobcat.runner.registered", new
        {
            runnerId = _runnerId, repository = repository ?? _checkout, branch = "main", suite = "Calculator.Specs", lane,
            modes = modes.Length > 0 ? modes : null, specs = Specs
        }))).StatusCode.ShouldBe(HttpStatusCode.Accepted);

    private async Task<JsonNode> runner()
        => JsonNode.Parse(await client().GetStringAsync($"/api/runners/{_runnerId}"))!;

    private async Task<HttpResponseMessage> ask(object body)
        => await client().PostAsJsonAsync($"/api/runners/{_runnerId}/commands", body);

    [Fact]
    public async Task A_runner_registers_with_a_cloudevent_and_is_listed_with_its_canonical_repository()
    {
        // Given a runner in a real checkout: this very repository
        var root = GitRemotes.FindRoot(AppContext.BaseDirectory)!;

        // When it registers
        await register(repository: root);

        // Then it is listed, with the checkout resolved to owner/name
        var view = await runner();
        view["repositorySlug"]?.GetValue<string>().ShouldBe(GitRemotes.SlugForRoot(root));
        view["specs"]!.GetValue<int>().ShouldBe(3);

        // And it offers cold runs only, because it named no modes
        view["modes"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["cold"]);
    }

    [Fact]
    public async Task A_cloudevent_that_is_not_a_runner_event_is_refused_and_invokes_nothing()
    {
        // Given a plan
        (await client().PostAsJsonAsync("/api/plans", new CreatePlanRequest("guarded", "Guarded", null, null, "spec")))
            .StatusCode.ShouldBe(HttpStatusCode.Created);

        // When an unauthenticated CloudEvent names a Stoat command instead of a runner event
        var response = await postEvent(cloudEvent("Stoat.Coordination.Plans.ArchivePlan", new { slug = "guarded", by = "a-stranger" }));

        // Then it is refused, and the plan is still active
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("not a runner-wire event");
        (await client().GetStringAsync("/api/plans")).ShouldContain("\"guarded\"");
    }

    [Fact]
    public async Task A_command_may_only_name_specs_the_runner_registered_and_modes_it_offers()
    {
        // Given a cold-only runner
        await register();

        // When a person asks it for a spec it does not have
        var foreign = await ask(new { specs = new[] { "Somebody/else" } });

        // Then nothing is sent, and it says which
        foreign.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await foreign.Content.ReadAsStringAsync()).ShouldContain("Somebody/else");

        // And a warm run is refused, because it never offered one
        (await ask(new { specs = new[] { "Calculator/adds" }, mode = "warm" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // And a feature expands to that feature's specs only
        var feature = JsonNode.Parse(await (await ask(new { feature = "Calculator" })).Content.ReadAsStringAsync())!;
        feature["specs"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["Calculator/adds", "Calculator/divides"]);
    }

    [Fact]
    public async Task A_projected_runner_that_offers_warm_is_offered_warm_and_sent_it()
    {
        // Given a projected suite's runner on Bobcat 0.31.0 or later, whose run bracket is per
        // request (JasperFx/bobcat#402), so it registers warm beside cold
        await register(lane: "projected", modes: ["cold", "warm"]);

        // Then the run buttons are offered both modes for it
        var candidate = JsonNode.Parse(await client().GetStringAsync("/api/runners/for?feature=Calculator"))!
            .AsArray().Single(x => x!["runnerId"]!.GetValue<string>() == _runnerId)!;
        candidate["lane"]!.GetValue<string>().ShouldBe("projected");
        candidate["modes"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["cold", "warm"]);

        // When a person asks it for a warm run
        var response = await ask(new { feature = "Calculator", mode = "warm" });

        // Then it is queued as warm: Stoat names no mode by lane, it offers what the runner registered
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["mode"]!.GetValue<string>().ShouldBe("warm");
    }

    [Fact]
    public async Task The_runners_that_can_run_a_spec_are_found_by_spec_or_by_feature()
    {
        // Given a registered runner
        await register();

        // Then it is offered for a spec it has, and for its feature
        (await client().GetStringAsync($"/api/runners/for?spec={Uri.EscapeDataString("Calculator/adds")}")).ShouldContain(_runnerId);
        (await client().GetStringAsync("/api/runners/for?feature=Wallet")).ShouldContain(_runnerId);

        // And not for one it lacks — which is an empty answer, not an error
        (await client().GetStringAsync($"/api/runners/for?spec={Uri.EscapeDataString("Somebody/else")}")).ShouldNotContain(_runnerId);
    }

    [Fact]
    public async Task A_slice_expands_to_its_bound_specs_on_stoats_side()
    {
        // Given a plan whose slice node binds two of the runner's specs
        await Host.Scenario(x =>
        {
            x.Put.Text("""
                schema: 1
                plan: demo
                nodes:
                  - id: divide
                    kind: slice
                    pattern: command
                    specs: [Calculator/divides, Wallet/credits]
                """).ToUrl("/api/plans/demo");
            x.StatusCodeShouldBe(200);
        });
        await register();

        // When a person runs the slice
        var queued = JsonNode.Parse(await (await ask(new { slice = new { plan = "demo", node = "divide" } })).Content.ReadAsStringAsync())!;

        // Then the runner is asked for exactly those identities
        queued["specs"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["Calculator/divides", "Wallet/credits"]);
    }

    [Fact]
    public async Task A_command_reaches_the_runner_on_its_stream_and_is_followed_to_the_run_it_caused()
    {
        // Given a registered runner listening on its stream
        await register();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/runners/{_runnerId}/commands");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var stream = await client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        stream.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");
        using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(cts.Token));

        // When a person asks it to run a spec
        var queued = JsonNode.Parse(await (await ask(new { specs = new[] { "Calculator/divides" } })).Content.ReadAsStringAsync())!;
        var commandId = queued["commandId"]!.GetValue<string>();

        // Then the runner receives it as a CloudEvent, with the SSE id set for Last-Event-ID
        // An SSE event is its fields up to a blank line, in whatever order the writer chose;
        // keep-alives are skipped, as a runner would.
        string? eventName = null, eventId = null, data = null;
        while (await reader.ReadLineAsync(cts.Token) is { } line)
        {
            if (line.Length == 0)
            {
                if (data is not null && eventName != "keepalive") break;
                eventName = eventId = data = null;
                continue;
            }

            if (line.StartsWith("event: ")) eventName = line["event: ".Length..];
            else if (line.StartsWith("id: ")) eventId = line["id: ".Length..];
            else if (line.StartsWith("data: ")) data = line["data: ".Length..];
        }

        eventName.ShouldBe("stoat.runner.command.run");
        eventId.ShouldBe(commandId);
        var ce = JsonNode.Parse(data!)!;
        ce["type"]!.GetValue<string>().ShouldBe("stoat.runner.command.run");
        ce["data"]!["specs"]![0]!.GetValue<string>().ShouldBe("Calculator/divides");
        ce["data"]!["mode"]!.GetValue<string>().ShouldBe("cold");

        // And the runner is shown connected, and the command as sent
        (await runner())["connected"]!.GetValue<bool>().ShouldBeTrue();

        // When the runner acknowledges it
        (await postEvent(cloudEvent("bobcat.runner.command.acknowledged", new { runnerId = _runnerId, commandId, accepted = true })))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the command reads as accepted
        var command = (await runner())["commands"]!.AsArray().Single()!;
        command["state"]!.GetValue<string>().ShouldBe("accepted");

        // When the run it caused starts, naming the command (JasperFx/bobcat#392)
        var runId = Guid.NewGuid();
        (await client().PostAsJsonAsync("/api/ingest", new
        {
            events = new object[]
            {
                new { type = "run_started", runId, suite = "Calculator.Specs", repository = "/code/somewhere", branch = "main",
                      mode = "in-process", startedAt = DateTimeOffset.UtcNow, totalScenarios = 1, command = commandId }
            }
        })).IsSuccessStatusCode.ShouldBeTrue();

        // Then the command links to that run
        (await runner())["commands"]![0]!["runId"]!.GetValue<string>().ShouldBe(runId.ToString());
    }
}
