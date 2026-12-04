using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Hosting.Setup;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The MCP endpoint introduces itself as critterstack: the name an agent's client shows for the server, the same name
/// <c>critterstack setup</c> writes into <c>.mcp.json</c>.
/// </summary>
[BobcatFeature("Mcp Server Info Http"), BobcatScenario]
public class McpServerInfoHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    [Fact]
    public async Task The_mcp_endpoint_names_itself_critterstack()
    {
        // When an agent's client opens a session
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"spec","version":"1"}}}""",
                Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await Host.Server.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // Then it names itself critterstack, with the tool's version
        response.IsSuccessStatusCode.ShouldBeTrue(text);
        var json = text.Split('\n').Select(x => x.Trim()).Where(x => x.StartsWith('{') || x.StartsWith("data:"))
            .Select(x => x.StartsWith("data:") ? x["data:".Length..].Trim() : x).First();
        var serverInfo = JsonNode.Parse(json)!["result"]!["serverInfo"]!;
        serverInfo["name"]!.GetValue<string>().ShouldBe("critterstack");
        serverInfo["name"]!.GetValue<string>().ShouldBe(ClaudeSetup.ServerName);
        serverInfo["version"]!.GetValue<string>().ShouldBe(SetupCommand.ToolVersion());
    }
}
