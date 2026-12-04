using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination;
using CritterStack.Coordination.Memories;
using Wolverine.Tracking;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// over the wire: Claude Code's hooks post their own payloads, and a session's journal reads
/// back what it did — the hook-captured half joined with its claim and the decision it recorded.
/// </summary>
[BobcatFeature("Session Journal"), BobcatScenario]
public class SessionJournalHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private readonly string _session = $"s-{Guid.NewGuid():N}";

    private async Task<HttpStatusCode> hook(string json)
    {
        using var response = await Host.Server.CreateClient().PostAsync("/api/agents/hooks",
            new StringContent(json, Encoding.UTF8, "application/json"));
        return response.StatusCode;
    }

    private string bash(string command, string stdout) => System.Text.Json.JsonSerializer.Serialize(new
    {
        session_id = _session, hook_event_name = "PostToolUse", cwd = "/code/critterstack", tool_name = "Bash",
        tool_input = new { command }, tool_response = new { stdout, stderr = "", interrupted = false }
    });

    private string commitHook(string sha) => bash("git commit -m 'Journal the session'", $"[main {sha}] Journal the session\n 3 files changed");

    [Fact]
    public async Task A_session_journal_reads_back_its_hooks_its_claim_and_the_decision_it_recorded()
    {
        // Given a session that started, claimed a node and recorded a decision
        (await hook($$"""{"session_id":"{{_session}}","hook_event_name":"SessionStart","source":"startup","cwd":"/code/critterstack"}"""))
            .ShouldBe(HttpStatusCode.Accepted);

        await Host.Scenario(x =>
        {
            x.Post.Json(new CreatePlanRequest("journal", "Journal", null, null, "spec")).ToUrl("/api/plans");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new PlanNodeRequest(new NodeSpec { Id = "gate", Kind = "test-run-gate", DependsOn = [] }, "spec"))
                .ToUrl("/api/plans/journal/nodes");
            x.StatusCodeShouldBe(201);
        });
        await Host.Scenario(x =>
        {
            x.Post.Json(new ClaimNodeRequest("agent-a", Session: _session)).ToUrl("/api/plans/journal/nodes/gate/claim");
            x.StatusCodeShouldBe(200);
        });

        await Host.InvokeMessageAndWaitAsync(new RecordMemory("chose-sse", "Chose SSE for the runner wire", "Lower latency than polling.",
            "decision", null, "session", _session, null, "agent", false, "agent-a"));

        // When it commits, and the same output reaches the hook twice
        (await hook(commitHook("0c2e2aa"))).ShouldBe(HttpStatusCode.Accepted);
        (await hook(commitHook("0c2e2aa"))).ShouldBe(HttpStatusCode.Accepted);

        // And an ordinary tool call arrives, which is no fact about the session
        (await hook(bash("ls", "a b")))
            .ShouldBe(HttpStatusCode.Accepted);

        // Then the journal reads back each thing once, oldest first, saying where each came from
        var journal = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync($"/api/agents/{_session}/journal"))!;
        var lines = journal["lines"]!.AsArray().Select(l => (Kind: l!["kind"]!.GetValue<string>(), Source: l["source"]!.GetValue<string>())).ToList();

        lines.ShouldBe([("started", "hook"), ("claim", "claim"), ("memory", "memory"), ("commit", "hook")]);
    }

    [Fact]
    public async Task A_payload_that_is_not_json_or_names_no_session_is_accepted_and_records_nothing()
    {
        // The hook never waits on critterstack and never sees an error from it.
        (await hook("not json")).ShouldBe(HttpStatusCode.Accepted);
        (await hook("""{"hook_event_name":"SessionStart"}""")).ShouldBe(HttpStatusCode.Accepted);

        var response = await Host.Server.CreateClient().GetAsync($"/api/agents/{_session}/journal");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
