using System.Net;
using System.Reflection;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Stoat.Coordination;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// stoat#178 over the wire: a run-plan worker's MCP <c>tools/list</c> is the worker profile, not the 71 tools a supervising
/// session has. Every worker of the 2026-10-26 plan carried ~67K characters of Stoat tool schema on every call it made.
/// </summary>
[BobcatFeature("Mcp Profile Http"), BobcatScenario]
public class McpProfileHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task<HttpResponseMessage> post(string url, string method, object? parameters = null)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method };
        if (parameters is not null) body["params"] = System.Text.Json.JsonSerializer.SerializeToNode(parameters);

        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The JSON-RPC answer, whether the server answered as JSON or as one server-sent event.</summary>
    private static async Task<JsonNode> answer(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.TrimStart().StartsWith('{')
            ? text
            : string.Join("", text.Split('\n').Where(x => x.StartsWith("data:", StringComparison.Ordinal)).Select(x => x["data:".Length..].Trim()));
        return JsonNode.Parse(json)!;
    }

    private static async Task<JsonNode> result(HttpResponseMessage response) => (await answer(response))["result"]!;

    private async Task<List<string>> toolsAt(string url)
        => (await result(await post(url, "tools/list")))["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToList();

    [Fact]
    public async Task A_workers_tools_list_is_the_worker_profile_and_a_supervisor_keeps_every_tool()
    {
        // When a worker lists its tools at the URL run-plan hands it
        var worker = await toolsAt("/api/mcp?profile=worker");

        // Then it gets exactly the worker profile
        worker.Order(StringComparer.Ordinal).ShouldBe(McpProfiles.WorkerTools.Order(StringComparer.Ordinal));
        worker.Count.ShouldBe(16, "the docs list sixteen worker tools");
        worker.ShouldContain("failing_tests", "a red gate's worker diagnoses before it retries (stoat#270)");
        worker.ShouldContain("record_memory", "workers are the sessions that hit the gotchas the learning loop records");

        // And a supervising session, asking with no profile, still gets the whole surface, authoring included
        var everything = await toolsAt("/api/mcp");
        everything.Count.ShouldBeGreaterThan(worker.Count);
        everything.ShouldContain("add_plan_node");
        worker.ShouldBeSubsetOf(everything);

        // And what a worker carries on every call is a fraction of it: on 2026-10-26 the whole surface was ~67K characters
        var workerSchema = (await result(await post("/api/mcp?profile=worker", "tools/list"))).ToJsonString().Length;
        var everySchema = (await result(await post("/api/mcp", "tools/list"))).ToJsonString().Length;
        workerSchema.ShouldBeLessThan(everySchema / 4, $"the worker profile's tools/list is {workerSchema} characters against {everySchema} for every tool");
    }

    [Fact]
    public async Task Ask_persons_park_limit_is_a_setting_and_never_an_argument()
    {
        // When a worker reads ask_person's schema (stoat#264)
        var tools = (await result(await post("/api/mcp?profile=worker", "tools/list")))["tools"]!.AsArray();
        var properties = tools.Single(x => x!["name"]!.GetValue<string>() == "ask_person")!["inputSchema"]!["properties"]!.AsObject();

        // Then it can keep waiting on a question, and how long one call parks is the server's to say
        properties.ShouldContainKey("questionId");
        properties.ShouldNotContainKey("wait");
    }

    [Fact]
    public async Task A_workers_report_node_links_the_pr_it_opened()
    {
        // When a worker reads report_node's schema (stoat#265)
        var tools = (await result(await post("/api/mcp?profile=worker", "tools/list")))["tools"]!.AsArray();
        var properties = tools.Single(x => x!["name"]!.GetValue<string>() == "report_node")!["inputSchema"]!["properties"]!.AsObject();

        // Then it can attach its PR to the node however the PR's body is worded
        properties.ShouldContainKey("pr");
    }

    [Fact]
    public async Task A_tool_class_never_goes_unserved_because_it_was_left_off_the_registration()
    {
        // Given every [McpServerTool] Stoat declares (stoat#244's sixteen relay tools shipped declared, tested and never registered)
        var declared = typeof(McpProfiles).Assembly.GetTypes()
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Select(x => x.GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>()?.Name)
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToList();

        // When a supervising session lists every tool
        var served = await toolsAt("/api/mcp");

        // Then each declared tool is served
        declared.ShouldNotBeEmpty();
        served.Order(StringComparer.Ordinal).ShouldBe(declared);
        served.ShouldContain("approve_for_agents");
    }

    [Fact]
    public async Task A_worker_cannot_call_a_tool_outside_its_profile()
    {
        // When a worker calls an authoring tool its profile does not list
        var said = await answer(await post("/api/mcp?profile=worker", "tools/call",
            new { name = "create_plan", arguments = new { slug = "sneaky", agent = "worker" } }));

        // Then it is refused, as a protocol error or a tool error, and nothing was created
        (said["error"] is not null || said["result"]?["isError"]?.GetValue<bool>() == true).ShouldBeTrue(said.ToJsonString());
        (await Host.Server.CreateClient().GetAsync("/api/plans/sneaky", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // Walking the docs as a new user (2026-10-27): plan_status takes slug, the work loop takes plan, and a guess of plan got
    // "An error occurred invoking 'plan_status'." and nothing to correct it with.
    [Fact]
    public async Task A_call_missing_an_argument_is_told_what_is_missing_and_what_the_tool_takes()
    {
        // When an agent calls plan_status the way the work-loop tools name a plan
        var said = await result(await post("/api/mcp", "tools/call", new { name = "plan_status", arguments = new { plan = "epic" } }));

        // Then it is a tool error that names the argument, the stranger it sent, and what the tool takes
        said["isError"]!.GetValue<bool>().ShouldBeTrue();
        JsonNode.Parse(said["content"]![0]!["text"]!.GetValue<string>())!["error"]!.GetValue<string>().ShouldBe(
            "plan_status needs 'slug'; it takes no 'plan'. plan_status takes 'slug'");
    }

    [Fact]
    public async Task A_call_with_its_arguments_is_answered_by_the_tool_as_before()
    {
        var said = await result(await post("/api/mcp", "tools/call", new { name = "plan_status", arguments = new { slug = "nothing-here" } }));

        // The tool's own answer, not the argument check's
        said["content"]![0]!["text"]!.GetValue<string>().ShouldNotContain("needs 'slug'");
    }

    [Fact]
    public async Task An_unknown_profile_is_refused_rather_than_served_as_everything()
    {
        var response = await post("/api/mcp?profile=wroker", "tools/list");
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("no MCP profile 'wroker'");
    }
}
