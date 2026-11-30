using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#102 over the wire: a resident plan runner registers, hears a person's command on its stream,
/// acknowledges it, and reports its state and callouts for the plan page. The registry is in memory and
/// not reset between specs, so each spec uses a runner id of its own.
/// </summary>
[BobcatFeature("Plan Runner Http"), BobcatScenario]
public class PlanRunnerHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private readonly string _runnerId = $"outbox-{Guid.NewGuid():N}"[..20];

    private HttpClient client() => Host.Server.CreateClient();

    private async Task givenAPlanAsync()
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("outbox", "Outbox", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "core-mode", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/outbox/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    private Task<HttpResponseMessage> register(string plan = "outbox", string? bodyId = null)
        => client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/register",
            new PlanRunnerRegistration(bodyId ?? _runnerId, plan, "/code/wolverine", "JasperFx/wolverine", "box", 4242, Paused: true));

    private Task<HttpResponseMessage> ask(string kind, string? node = null)
        => client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/commands", new PlanRunnerCommandRequest(kind, node, "jeremy"));

    private async Task<JsonNode> runner()
        => JsonNode.Parse(await client().GetStringAsync("/api/plans/runners"))!.AsArray()
            .Single(x => x!["runnerId"]!.GetValue<string>() == _runnerId)!;

    /// <summary>The first command on the runner's stream, as the runner reads it.</summary>
    private async Task<PlanRunnerCommand> firstCommand()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/plans/runners/{_runnerId}/commands");
        using var response = await client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
        await foreach (var item in SseParser.Create(body).EnumerateAsync(cts.Token))
        {
            if (item.EventType != PlanRunnerEndpoints.CommandEvent) continue;
            item.EventId.ShouldNotBeNull();
            return JsonSerializer.Deserialize<PlanRunnerCommand>(item.Data, PlanRunnerEndpoints.Json)!;
        }

        throw new InvalidOperationException("the stream ended with no command");
    }

    [Fact]
    public async Task A_paused_runner_registers_hears_a_persons_start_and_its_acknowledgement_shows()
    {
        // Given a plan, and a runner that registered paused
        await givenAPlanAsync();
        (await register()).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await runner())["state"]!.GetValue<string>().ShouldBe("paused");

        // When a person presses Start
        var asked = await ask("start");
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var commandId = JsonNode.Parse(await asked.Content.ReadAsStringAsync())!["commandId"]!.GetValue<Guid>();

        // Then the runner hears it on its stream
        var command = await firstCommand();
        command.CommandId.ShouldBe(commandId);
        command.Kind.ShouldBe("start");
        command.By.ShouldBe("jeremy");

        // When it acknowledges and reports itself running, with a callout
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/acks", new PlanRunnerAck(commandId, true, "started by jeremy")))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status", new PlanRunnerStatus("running", ["core-mode"],
            [new PlanRunnerCallout("give-up", "ship", "given up after 2 attempt(s)", DateTimeOffset.UtcNow)])))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the plan page sees all of it
        var view = await runner();
        view["state"]!.GetValue<string>().ShouldBe("running");
        view["running"]!.AsArray().Single()!.GetValue<string>().ShouldBe("core-mode");
        view["callouts"]!.AsArray().Single()!["kind"]!.GetValue<string>().ShouldBe("give-up");
        view["commands"]!.AsArray().Single()!["state"]!.GetValue<string>().ShouldBe("accepted");
    }

    [Fact]
    public async Task A_ready_node_says_the_runner_is_paused_and_by_whom_until_a_person_resumes_it()
    {
        // Given a plan with a ready gate, and a runner running two agents at once
        await givenAPlanAsync();
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/register",
            new PlanRunnerRegistration(_runnerId, "outbox", $"/code/wolverine-{_runnerId}", null, "box", 4242, Paused: false, Parallel: 2)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status", new PlanRunnerStatus("running", [], [])))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await launchOfCoreMode())["reason"]!.GetValue<string>().ShouldBe(LaunchReasons.Next);

        // When a person pauses it, and the runner acknowledges and reports itself paused
        var asked = await ask("pause");
        var commandId = JsonNode.Parse(await asked.Content.ReadAsStringAsync())!["commandId"]!.GetValue<Guid>();
        var command = await firstCommand();
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/acks", new PlanRunnerAck(commandId, true, "paused by jeremy")))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status",
            new PlanRunnerStatus("paused", [], [], Paused: new PlanRunnerPause(command.By, command.At)))).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the plan's status carries the runner's state, and the ready gate says it is held by the pause and whose it is
        var status = JsonNode.Parse(await client().GetStringAsync("/api/plans/outbox/status"))!;
        status["runner"]!["state"]!.GetValue<string>().ShouldBe("paused");
        status["runner"]!["paused"]!["by"]!.GetValue<string>().ShouldBe("jeremy");
        status["runner"]!["parallel"]!.GetValue<int>().ShouldBe(2);
        var launch = await launchOfCoreMode();
        launch["reason"]!.GetValue<string>().ShouldBe(LaunchReasons.Paused);
        launch["detail"]!.GetValue<string>().ShouldContain("paused by jeremy");

        // When a person resumes it, and the runner says so
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status", new PlanRunnerStatus("running", [], [])))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the pause no longer holds it
        (await launchOfCoreMode())["reason"]!.GetValue<string>().ShouldBe(LaunchReasons.Next);
    }

    private async Task<JsonNode> launchOfCoreMode()
        => JsonNode.Parse(await client().GetStringAsync("/api/plans/outbox/status"))!["nodes"]!.AsArray()
            .Single(x => x!["id"]!.GetValue<string>() == "core-mode")!["launch"]!;

    [Fact]
    public async Task A_callout_carries_the_command_that_resumes_the_agent_in_its_own_context()
    {
        // Given a plan and a running runner
        await givenAPlanAsync();
        (await register()).StatusCode.ShouldBe(HttpStatusCode.OK);

        // When it reports a give-up on a node whose agent it launched with a preset session
        var resume = new AgentResume("0d7c6a3e", "/code/wolverine-ship", "cd /code/wolverine-ship && claude --resume 0d7c6a3e");
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status", new PlanRunnerStatus("running", [],
            [new PlanRunnerCallout("give-up", "ship", "given up after 1 attempt(s)", DateTimeOffset.UtcNow, resume)])))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Then the plan page gets the session, the worktree and the command to run
        var said = (await runner())["callouts"]!.AsArray().Single()!["resume"]!;
        said["session"]!.GetValue<string>().ShouldBe("0d7c6a3e");
        said["worktree"]!.GetValue<string>().ShouldBe("/code/wolverine-ship");
        said["command"]!.GetValue<string>().ShouldBe("cd /code/wolverine-ship && claude --resume 0d7c6a3e");
    }

    [Fact]
    public async Task Restarting_a_node_needs_one_the_plan_has()
    {
        // Given a registered runner
        await givenAPlanAsync();
        (await register()).StatusCode.ShouldBe(HttpStatusCode.OK);

        // When a person restarts with no node, a node the plan lacks, and a real one
        // Then the first two are refused and the third is queued
        (await ask("restart-node")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ask("restart-node", "nothing")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ask("restart-node", "core-mode")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Dismissing_a_question_names_a_node_of_the_plan_and_reaches_the_runner()
    {
        // Given a registered runner
        await givenAPlanAsync();
        (await register()).StatusCode.ShouldBe(HttpStatusCode.OK);

        // When a person dismisses a question with no node, on a node the plan lacks, and on a real one
        // Then the first two are refused, and the third reaches the runner naming the node
        (await ask("dismiss-question")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ask("dismiss-question", "nothing")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ask("dismiss-question", "core-mode")).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var command = await firstCommand();
        command.Kind.ShouldBe("dismiss-question");
        command.Node.ShouldBe("core-mode");
    }

    [Fact]
    public async Task A_command_the_runner_does_not_know_or_aimed_at_no_runner_is_refused()
    {
        // Given a registered runner
        await givenAPlanAsync();
        (await register()).StatusCode.ShouldBe(HttpStatusCode.OK);

        // When a person sends nonsense, or a plan-wide command with a node, or asks a runner that is not there
        // Then each is refused, and nothing is queued
        (await ask("explode")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ask("pause", "core-mode")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client().PostAsJsonAsync("/api/plans/runners/nobody/commands", new PlanRunnerCommandRequest("pause", null, "jeremy")))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await runner())["commands"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_runner_for_no_active_plan_or_under_another_id_cannot_register()
    {
        // Given a plan
        await givenAPlanAsync();

        // When a runner registers for a plan that does not exist, or with a body naming another runner
        // Then both are refused
        (await register(plan: "nowhere")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await register(bodyId: "someone-else")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_status_from_a_runner_stoat_forgot_is_a_404_that_tells_it_to_register_again()
    {
        // When a runner reports before registering (Stoat restarted under it)
        // Then it is told so
        (await client().PostAsJsonAsync($"/api/plans/runners/{_runnerId}/status", new PlanRunnerStatus("running", [], [])))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
