using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The MCP endpoint is stateless (<c>WithHttpTransport(o => o.Stateless = true)</c> in Program.cs): it hands out no session,
/// and everything the server does per request still runs on a request that names none. Pinned when the server moved to
/// ModelContextProtocol 2 (critterstack#12): what runs per request here is the call filter (McpArguments), which tells an
/// agent which argument it got wrong instead of the SDK's "An error occurred invoking".
/// </summary>
[BobcatFeature("Mcp Stateless Http"), BobcatScenario]
public class McpStatelessHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task<(HttpResponseMessage Response, JsonNode Answer)> postAsync(string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var response = await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.ShouldBeTrue(text);

        var json = text.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith('{') || x.StartsWith("data:"))
            .Select(x => x.StartsWith("data:") ? x["data:".Length..].Trim() : x).First();
        return (response, JsonNode.Parse(json)!);
    }

    [Fact]
    public async Task The_mcp_endpoint_hands_out_no_session_and_checks_every_call_on_its_own()
    {
        // When an agent's client opens a session
        var (opened, _) = await postAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"spec","version":"1"}}}""");

        // Then the server hands out no session to come back to
        opened.Headers.Contains("Mcp-Session-Id").ShouldBeFalse();

        // And two calls naming no session, each with the plan misnamed, are each told what plan_status takes
        foreach (var id in new[] { 2, 3 })
        {
            var (_, answer) = await postAsync(
                """{"jsonrpc":"2.0","id":""" + id + ""","method":"tools/call","params":{"name":"plan_status","arguments":{"plan":"nope"}}}""");
            var result = answer["result"]!;
            result["isError"]!.GetValue<bool>().ShouldBeTrue();
            var text = JsonNode.Parse(result["content"]!.AsArray().Single()!["text"]!.GetValue<string>())!["error"]!.GetValue<string>();
            text.ShouldContain("plan_status needs 'slug'");
            text.ShouldContain("it takes no 'plan'");
        }
    }

    [Fact]
    public async Task A_tool_class_is_never_left_off_the_mcp_server()
    {
        // critterstack#51's ProgressTools carried [McpServerToolType] and was never passed to WithTools, so a served host listed 86
        // tools, not 91, and nothing failed. Every tool of every such class in the app's assembly is listed, whatever the class.
        var expected = typeof(CritterStack.Coordination.PlanTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolTypeAttribute), false).Length > 0)
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance)
                .Select(m => (Type: t.Name, Tool: (m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)
                    .SingleOrDefault() as ModelContextProtocol.Server.McpServerToolAttribute)?.Name)))
            .Where(x => x.Tool is not null)
            .ToList();
        expected.ShouldNotBeEmpty();

        var (_, answer) = await postAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
        var listed = answer["result"]!["tools"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ToHashSet();

        expected.Where(x => !listed.Contains(x.Tool!)).Select(x => $"{x.Type}.{x.Tool}").ShouldBeEmpty();
    }
}
