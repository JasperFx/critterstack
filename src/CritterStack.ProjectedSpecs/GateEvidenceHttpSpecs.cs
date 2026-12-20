using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using JasperFx.Events.Documents;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination;
using CritterStack.Coordination.Gates;
using CritterStack.Security;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Over REST, and <c>critterstack gate exec</c> end to end against the booted host: a gate whose
/// suite reports to no Bobcat monitor is still proven by observation, and an agent's word moves it
/// only where a person said it may.
/// </summary>
[BobcatFeature("Gate Evidence Http"), BobcatScenario]
public class GateEvidenceHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task givenAGatedPlanAsync()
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
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "ship", Kind = "issue", Repo = "JasperFx/wolverine", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/outbox/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    private async Task<JsonNode> gateAsync()
    {
        var status = JsonNode.Parse(await Host.GetAsText("/api/plans/outbox/status"))!;
        return status["nodes"]!.AsArray().Single(x => x!["id"]!.GetValue<string>() == "core-mode")!;
    }

    private Task<int> gateExecAsync(string target, params string[] command)
        => gateExecAsync(target, TextWriter.Null, command);

    private Task<int> gateExecAsync(string target, TextWriter log, params string[] command)
        => GateExec.RunAsync(
            new GateExec.Options(target.Split('/')[0], target.Split('/')[1], null, "http://unused", command),
            Host.Server.CreateClient(), OutsideAnyCheckout, log, TextWriter.Null);

    [Fact]
    public async Task A_command_run_through_gate_exec_proves_the_gate_by_its_exit_code()
    {
        // Given a plan with a test-run gate whose suite reports to no Bobcat monitor
        await givenAGatedPlanAsync();

        // When its suite is run through critterstack gate exec and exits 0
        var exit = await gateExecAsync("outbox/core-mode", "/bin/sh", "-c", "exit 0");

        // Then the gate is done, and says the evidence was gate exec
        exit.ShouldBe(0);
        var gate = await gateAsync();
        gate["status"]!.GetValue<string>().ShouldBe("done");
        gate["evidence"]!.GetValue<string>().ShouldBe("exec");
    }

    [Fact]
    public async Task A_failing_command_fails_the_gate_and_its_exit_code_is_the_callers()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();

        // When the suite exits 3 under critterstack gate exec
        var exit = await gateExecAsync("outbox/core-mode", "/bin/sh", "-c", "exit 3");

        // Then the caller sees 3, and the gate failed with it
        exit.ShouldBe(3);
        var gate = await gateAsync();
        gate["status"]!.GetValue<string>().ShouldBe("failed");
        gate["detail"]!.GetValue<string>().ShouldContain("exited 3");
    }

    [Fact]
    public async Task A_failing_command_says_why_on_the_gate_and_gate_exec_says_it_was_recorded()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();
        var log = new StringWriter();

        // When the suite fails to build under critterstack gate exec
        var exit = await gateExecAsync("outbox/core-mode", log, "/bin/sh", "-c",
            "echo 'Http.csproj : error NETSDK1005: no target for net9.0'; echo 'Build FAILED.'; exit 1");

        // Then the gate's detail says how long it ran and why, and the agent was told the run counted
        exit.ShouldBe(1);
        var gate = await gateAsync();
        gate["status"]!.GetValue<string>().ShouldBe("failed");
        gate["detail"]!.GetValue<string>().ShouldMatch(@"exited 1 after \d+s: Http\.csproj : error NETSDK1005: no target for net9\.0");
        log.ToString().ShouldContain("critterstack: a run for outbox/core-mode is running (run ");
        log.ToString().ShouldMatch(@"critterstack: a run for outbox/core-mode finished: failed \(exit 1\) after \d+s, exit code 1 — recorded");
    }

    [Fact]
    public async Task A_finish_posted_with_an_oversized_tail_is_bounded_by_the_server()
    {
        // Given a gated plan and a run started on it
        await givenAGatedPlanAsync();
        var runId = Guid.NewGuid();
        await Host.Scenario(x =>
        {
            x.Post.Json(new GateRunStartRequest(runId, null, "dotnet test", null, false, "box")).ToUrl("/api/plans/outbox/nodes/core-mode/gate-runs");
            x.StatusCodeShouldBe(200);
        });

        // When its finish carries 50 KB of output
        await Host.Scenario(x =>
        {
            x.Post.Json(new GateRunFinishRequest(1, 7, string.Concat(Enumerable.Repeat("noise\n", 10_000)) + "the last line"))
                .ToUrl($"/api/plans/outbox/nodes/core-mode/gate-runs/{runId}/finish");
            x.StatusCodeShouldBe(200);
        });

        // Then the gate keeps only the end of it, and says why from it
        await using var session = Host.Services.GetRequiredService<IDocumentSessionFactory>().QuerySession();
        var evidence = await session.LoadAsync<GateEvidence>(GateEvidence.KeyFor("outbox", "core-mode"));
        evidence!.Runs[""].OutputTail!.Length.ShouldBeLessThanOrEqualTo(GateOutput.TailLimit);
        evidence.Runs[""].OutputTail!.ShouldEndWith("the last line");
        (await gateAsync())["detail"]!.GetValue<string>().ShouldContain("exited 1 after 7s: the last line");
    }

    [Fact]
    public async Task CritterStack_refusing_the_evidence_never_fails_the_command()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();

        // When gate exec names a node that is not a gate
        var exit = await gateExecAsync("outbox/ship", "/bin/sh", "-c", "exit 0");

        // Then the command's own result still stands
        exit.ShouldBe(0);
    }

    [Fact]
    public async Task A_run_on_a_node_that_is_not_a_gate_is_a_400_and_on_no_plan_a_404()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();
        var start = new GateRunStartRequest(Guid.NewGuid(), null, "dotnet test", null, false, "box");

        // When a run is posted against an issue node, and against a plan that does not exist
        // Then the first is refused and the second is not found
        await Host.Scenario(x =>
        {
            x.Post.Json(start).ToUrl("/api/plans/outbox/nodes/ship/gate-runs");
            x.StatusCodeShouldBe(400);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(start).ToUrl("/api/plans/nowhere/nodes/core-mode/gate-runs");
            x.StatusCodeShouldBe(404);
        });
    }

    [Fact]
    public async Task A_finish_for_a_run_nobody_started_is_refused()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();

        // When a finish arrives for a run id the gate never saw
        // Then it is refused
        await Host.Scenario(x =>
        {
            x.Post.Json(new GateRunFinishRequest(0)).ToUrl($"/api/plans/outbox/nodes/core-mode/gate-runs/{Guid.NewGuid()}/finish");
            x.StatusCodeShouldBe(400);
        });
    }

    [Fact]
    public async Task An_asserted_result_counts_only_once_a_person_allows_it_and_stops_counting_when_withdrawn()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();

        // When an agent asserts the gate passed
        var said = await Host.Scenario(x =>
        {
            x.Post.Json(new GateResultRequest(true, "claude", "ran it by hand")).ToUrl("/api/plans/outbox/nodes/core-mode/gate-result");
            x.StatusCodeShouldBe(200);
        });

        // Then it is recorded, it does not count, and nothing decided the gate
        // (the spec host polls no Bobcat, so an unproven gate reads "unknown" here, not "waiting")
        var answer = JsonNode.Parse(await said.ReadAsTextAsync())!;
        answer["recorded"]!.GetValue<bool>().ShouldBeTrue();
        answer["counts"]!.GetValue<bool>().ShouldBeFalse();
        var unproven = await gateAsync();
        unproven["status"]!.GetValue<string>().ShouldNotBe("done");
        unproven["evidence"].ShouldBeNull();

        // When a person allows asserted results on the gate
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/core-mode/allow-asserted?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // Then the assertion decides it, as asserted evidence, and the grant names who
        var gate = await gateAsync();
        gate["status"]!.GetValue<string>().ShouldBe("done");
        gate["evidence"]!.GetValue<string>().ShouldBe("asserted");
        gate["assertionsAllowed"]!["by"]!.GetValue<string>().ShouldBe("jeremy");

        // When the person withdraws it
        await Host.Scenario(x =>
        {
            x.Delete.Url("/api/plans/outbox/nodes/core-mode/allow-asserted?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // Then the assertion no longer decides it
        var withdrawn = await gateAsync();
        withdrawn["status"]!.GetValue<string>().ShouldNotBe("done");
        withdrawn["evidence"].ShouldBeNull();
    }

    [Fact]
    public async Task Only_a_test_run_gate_can_be_allowed_asserted_results()
    {
        // Given a gated plan
        await givenAGatedPlanAsync();

        // When a person tries to allow assertions on an issue node, and on a node that is not there
        // Then both are refused
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/ship/allow-asserted?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(400);
        });
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/nothing/allow-asserted?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(400);
        });
    }

    [Fact]
    public async Task Changing_the_gate_clears_the_grant_it_was_given()
    {
        // Given a gate a person allowed asserted results on
        await givenAGatedPlanAsync();
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/core-mode/allow-asserted?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });

        // When the gate is changed
        await Host.Scenario(x =>
        {
            x.Put.Json(new PlanNodeRequest(new NodeSpec { Id = "core-mode", Kind = "test-run-gate", Title = "CoreTests green, now with more", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/outbox/nodes/core-mode");
            x.StatusCodeShouldBe(200);
        });

        // Then the grant is gone: it covered the gate the person saw
        (await gateAsync())["assertionsAllowed"].ShouldBeNull();
    }

    [Fact]
    public async Task A_gate_of_declared_steps_is_done_only_when_every_step_has_passed_under_gate_exec()
    {
        // Given a gate that declares two steps
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("stepped", "Stepped", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec
            {
                Id = "suite", Kind = "test-run-gate", DependsOn = [],
                Steps = [new GateStepSpec { Id = "core", Run = "/bin/sh -c 'exit 0'" }, new GateStepSpec { Id = "postgres", Title = "PostgresqlTests" }]
            }, "spec")).ToUrl("/api/plans/stepped/nodes");
            x.StatusCodeShouldBe(201);
        });

        Task<int> step(string id, string exit) => GateExec.RunAsync(
            new GateExec.Options("stepped", "suite", id, "http://unused", ["/bin/sh", "-c", $"exit {exit}"]),
            Host.Server.CreateClient(), OutsideAnyCheckout, TextWriter.Null);

        async Task<JsonNode> suite()
            => JsonNode.Parse(await Host.GetAsText("/api/plans/stepped/status"))!["nodes"]!.AsArray().Single()!;

        // When only the first step passes
        (await step("core", "0")).ShouldBe(0);

        // Then the gate is not done, and each step says where it stands
        var half = await suite();
        half["status"]!.GetValue<string>().ShouldBe("waiting");
        half["steps"]!.AsArray().Select(x => x!["state"]!.GetValue<string>()).ShouldBe(["passed", "pending"]);

        // When the second step passes too
        (await step("postgres", "0")).ShouldBe(0);

        // Then the gate is done
        (await suite())["status"]!.GetValue<string>().ShouldBe("done");
    }

    private async Task givenAGateOfStepsAsync(params GateStepSpec[] steps)
    {
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("parallel", "Parallel", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "suite", Kind = "test-run-gate", DependsOn = [], Steps = steps.ToList() }, "spec"))
                .ToUrl("/api/plans/parallel/nodes");
            x.StatusCodeShouldBe(201);
        });
    }

    private async Task<JsonNode> parallelSuiteAsync()
        => JsonNode.Parse(await Host.GetAsText("/api/plans/parallel/status"))!["nodes"]!.AsArray().Single()!;

    private Task<int> gateRunAsync(int parallel, string directory, TextWriter? log = null)
        => GateRunCommand.RunAsync(new GateRunCommand.Options("parallel", "suite", parallel, [], "http://unused"),
            Host.Server.CreateClient(), directory, log ?? TextWriter.Null, TextWriter.Null);

    [Fact]
    public async Task Gate_run_runs_every_declared_step_side_by_side_and_records_each_one()
    {
        // Given a gate of six steps that all finish at the same moment
        var steps = Enumerable.Range(1, 6).Select(i => new GateStepSpec { Id = $"step{i}", Run = "/bin/sh -c 'sleep 0.3'" }).ToArray();
        await givenAGateOfStepsAsync(steps);
        var log = new StringWriter();

        // When critterstack gate run runs them six at once
        var exit = await gateRunAsync(6, Path.GetTempPath(), log);

        // Then every start and finish raced onto the gate's one stream and every one was recorded, so the gate is done
        exit.ShouldBe(0);
        log.ToString().ShouldNotContain("NOT recorded");
        var suite = await parallelSuiteAsync();
        suite["steps"]!.AsArray().Select(x => x!["state"]!.GetValue<string>()).ShouldBe(Enumerable.Repeat("passed", 6));
        suite["status"]!.GetValue<string>().ShouldBe("done");
    }

    [Fact]
    public async Task Gate_run_records_each_step_as_it_finishes_without_waiting_for_the_rest()
    {
        // Given a gate of a quick step and a step that waits to be let go
        var directory = Path.Combine(Path.GetTempPath(), "critterstack-gate-run-spec", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await givenAGateOfStepsAsync(
                new GateStepSpec { Id = "quick", Run = "/bin/sh -c 'exit 0'" },
                new GateStepSpec { Id = "slow", Run = "/bin/sh -c 'while [ ! -f go ]; do sleep 0.05; done; exit 1'" });

            // When critterstack gate run runs both at once
            var running = gateRunAsync(2, directory);

            // Then the quick step reads passed while the slow one is still running
            var states = Array.Empty<string>();
            for (var i = 0; i < 200 && !states.SequenceEqual(["passed", "running"]); i++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
                states = (await parallelSuiteAsync())["steps"]!.AsArray().Select(x => x!["state"]!.GetValue<string>()).ToArray();
            }

            states.ShouldBe(["passed", "running"]);
            running.IsCompleted.ShouldBeFalse();

            // And when the slow step is let go and fails, the run's exit code is its, and the gate failed with it
            await File.WriteAllTextAsync(Path.Combine(directory, "go"), "", TestContext.Current.CancellationToken);
            (await running).ShouldBe(1);
            (await parallelSuiteAsync())["status"]!.GetValue<string>().ShouldBe("failed");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_step_passed_under_another_command_than_declared_does_not_count()
    {
        // Given a gate whose one step declares its command
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("declared", "Declared", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec
            {
                Id = "suite", Kind = "test-run-gate", DependsOn = [], Steps = [new GateStepSpec { Id = "http", Run = "/bin/sh -c 'exit 0'" }]
            }, "spec")).ToUrl("/api/plans/declared/nodes");
            x.StatusCodeShouldBe(201);
        });

        // When the step is run green under a different command
        (await GateExec.RunAsync(new GateExec.Options("declared", "suite", "http", "http://unused", ["/bin/sh", "-c", "true"]),
            Host.Server.CreateClient(), OutsideAnyCheckout, TextWriter.Null, TextWriter.Null)).ShouldBe(0);

        // Then the step is a mismatch, the gate is not done, and the detail says what ran and what was declared
        var suite = JsonNode.Parse(await Host.GetAsText("/api/plans/declared/status"))!["nodes"]!.AsArray().Single()!;
        suite["status"]!.GetValue<string>().ShouldBe("failed");
        suite["steps"]!.AsArray().Single()!["state"]!.GetValue<string>().ShouldBe("mismatch");
        suite["detail"]!.GetValue<string>().ShouldContain("ran `/bin/sh -c true`, declared `/bin/sh -c 'exit 0'`");
    }

    [Fact]
    public async Task A_step_written_against_a_checkout_is_warned_about_and_still_saved()
    {
        // Given a plan, and a checkout whose test project targets net10.0 only
        var checkout = Directory.CreateTempSubdirectory("critterstack-checkout").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(checkout, "src", "Http.Tests"));
            await File.WriteAllTextAsync(Path.Combine(checkout, "src", "Http.Tests", "Http.Tests.csproj"),
                "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"xunit.v3\" /></ItemGroup></Project>");
            await Host.Scenario(x =>
            {
                x.Post.Json(new CreatePlanRequest("checked", "Checked", null, null, "spec")).ToUrl("/api/plans");
                x.StatusCodeShouldBe(201);
            });

            // When a gate step asking for net9.0 is added against that checkout
            var added = await Host.Scenario(x =>
            {
                x.Post.Json(new PlanNodeRequest(new NodeSpec
                {
                    Id = "pass", Kind = "test-run-gate", DependsOn = [],
                    Steps = [new GateStepSpec { Id = "http", Run = "dotnet test --project src/Http.Tests -f net9.0" }]
                }, "spec", checkout)).ToUrl("/api/plans/checked/nodes");
                x.StatusCodeShouldBe(201);
            });

            // Then it is saved, and the answer warns that the project does not target net9.0
            var answer = JsonNode.Parse(await added.ReadAsTextAsync())!;
            answer["nodes"]!.AsArray().Single()!["id"]!.GetValue<string>().ShouldBe("pass");
            answer["warnings"]!.AsArray().Single()!.GetValue<string>().ShouldBe("pass/http: src/Http.Tests/Http.Tests.csproj targets net10.0, not net9.0");
        }
        finally
        {
            Directory.Delete(checkout, recursive: true);
        }
    }

    [Fact]
    public async Task A_person_asking_to_re_verify_a_done_gate_makes_it_stale_and_ready_and_only_a_gate_takes_it()
    {
        // Given a gate proven by gate exec
        await givenAGatedPlanAsync();
        (await gateExecAsync("outbox/core-mode", "/bin/sh", "-c", "exit 0")).ShouldBe(0);
        (await gateAsync())["status"]!.GetValue<string>().ShouldBe("done");

        // When a person asks for it to be verified again, and for an issue node too
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/core-mode/reverify?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(200);
        });
        await Host.Scenario(x =>
        {
            x.Post.Url("/api/plans/outbox/nodes/ship/reverify?by=jeremy");
            NoBody(x);
            x.WithRequestHeader(LocalPersonRequest.Header, "page");
            x.StatusCodeShouldBe(400);
        });

        // Then the gate is stale and ready, naming who asked; and a fresh pass makes it done again
        var gate = await gateAsync();
        gate["status"]!.GetValue<string>().ShouldBe("stale");
        gate["ready"]!.GetValue<bool>().ShouldBeTrue();
        gate["detail"]!.GetValue<string>().ShouldContain("jeremy asked for it to be verified again");

        await Task.Delay(20);
        (await gateExecAsync("outbox/core-mode", "/bin/sh", "-c", "exit 0")).ShouldBe(0);
        (await gateAsync())["status"]!.GetValue<string>().ShouldBe("done");
    }
}
