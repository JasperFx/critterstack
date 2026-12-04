using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Sessions;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// over the wire: <c>GET /api/agents/{sessionId}/runs</c>, the test runs that belong to one
/// agent, each under the strongest link it has and saying which. The link rules themselves are pinned
/// purely in <c>AgentRunsTests</c>; these specs pin that the route joins the roster to the runs the
/// console really ingested.
/// </summary>
[BobcatFeature("Agent Runs Http"), BobcatScenario]
public class AgentRunsHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    // The run registry is in memory, outside the store the host resets between tests, so every
    // test brings its own session, its own checkout and its own run ids.
    private readonly string _session = $"s-{Guid.NewGuid():N}";
    private readonly string _tree = $"/code/agent-runs-{Guid.NewGuid():N}";

    private HttpClient client() => Host.Server.CreateClient();

    // Declared from THIS box, so the session's tree is its plain cwd and a run's checkout can match it.
    private async Task declare()
        => (await client().PostAsJsonAsync($"/api/agents/{_session}/declare",
            new DeclareAgentRequest("codex", Environment.MachineName, _tree, "JasperFx/critterstack", "main", "build ")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

    private async Task<Guid> runStarted(DateTimeOffset startedAt, string? repository = null, string? tag = null, string? session = null)
    {
        var runId = Guid.NewGuid();
        (await client().PostAsJsonAsync("/api/ingest", new
        {
            events = new object[]
            {
                new { type = "run_started", runId, suite = "Calculator.Specs", repository = repository ?? $"/code/elsewhere-{Guid.NewGuid():N}",
                      branch = "main", mode = "in-process", startedAt, totalScenarios = 1, tag, session }
            }
        })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        return runId;
    }

    private async Task<List<(Guid RunId, string Link)>> runs()
    {
        var response = await client().GetAsync($"/api/agents/{_session}/runs");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsArray()
            .Select(x => (Guid.Parse(x!["run"]!["runId"]!.GetValue<string>()), x["link"]!.GetValue<string>()))
            .ToList();
    }

    [Fact]
    public async Task An_agents_runs_come_back_newest_first_each_labelled_with_the_strongest_link_it_has()
    {
        // Given a declared agent holding a claim on agent-runs/gate, made from its own session
        await declare();
        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("agent-runs", "Agent Runs", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/agent-runs/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("codex", Session: _session)).ToUrl("/api/plans/agent-runs/nodes/gate/claim");
            x.StatusCodeShouldBe(200);
        });

        var start = DateTimeOffset.UtcNow.AddMinutes(-10);

        // And a run the session stamped as its own, from some other checkout
        var bySession = await runStarted(start, session: _session);

        // And a run tagged for the node it holds, launched by nobody it can name
        var byClaim = await runStarted(start.AddMinutes(1), tag: "agent-runs/gate");

        // And an unstamped run in the agent's own checkout
        var inferred = await runStarted(start.AddMinutes(2), repository: _tree);

        // And a run stamped with the session AND tagged for its node, which is still only listed once
        var both = await runStarted(start.AddMinutes(3), tag: "agent-runs/gate", session: _session);

        // When anyone reads the agent's runs
        var listed = await runs();

        // Then each run is there once, newest first, under its strongest link
        listed.ShouldBe([
            (both, AgentRuns.BySession),
            (inferred, AgentRuns.Inferred),
            (byClaim, AgentRuns.ByClaim),
            (bySession, AgentRuns.BySession)
        ]);
    }

    [Fact]
    public async Task A_run_another_session_stamped_is_never_inferred_onto_an_agent_that_shares_its_checkout()
    {
        // Given a declared agent
        await declare();

        // When another session runs the suite in the same checkout
        await runStarted(DateTimeOffset.UtcNow, repository: _tree, session: $"s-other-{Guid.NewGuid():N}");

        // And an unrelated run happens somewhere else entirely
        await runStarted(DateTimeOffset.UtcNow);

        // Then neither is this agent's: an empty answer, not an error
        (await runs()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_runs_of_a_session_the_roster_does_not_know_are_not_found()
    {
        // Given a run stamped by a session nothing has declared or observed
        await runStarted(DateTimeOffset.UtcNow, session: _session);

        // When anyone reads that session's runs
        var response = await client().GetAsync($"/api/agents/{_session}/runs");

        // Then the session is not found, however many runs name it
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
