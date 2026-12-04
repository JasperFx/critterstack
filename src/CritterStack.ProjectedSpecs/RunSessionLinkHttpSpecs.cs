using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Coordination.Sessions;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// Who ran a run, over the wire (bobcat#906): the composed run console asks <c>GET /api/session-links/{session}</c> what to call a
/// run's agent session and where its page is, and critterstack answers from its own roster, linking to the Agents page. The
/// naming rule itself is pinned purely in <c>RunSessionLinksTests</c>.
/// </summary>
[BobcatFeature("Run Session Links Http"), BobcatScenario]
public class RunSessionLinkHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private readonly string _session = $"s-{Guid.NewGuid():N}";

    private HttpClient client() => Host.Server.CreateClient();

    private async Task<JsonNode> link(string session)
    {
        var response = await client().GetAsync($"/api/session-links/{session}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    [Fact]
    public async Task A_runs_session_reads_as_its_name_on_the_agents_page_and_links_there()
    {
        // Given an agent critterstack knows, by the name it declared
        (await client().PostAsJsonAsync($"/api/agents/{_session}/declare",
            new DeclareAgentRequest("net11-worker", Environment.MachineName, "/code/run-links", "JasperFx/critterstack", "main", "build")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // When the run console asks who ran a run from that session
        var answer = await link(_session);

        // Then it shows that name, linked to the session's page
        answer["label"]!.GetValue<string>().ShouldBe("net11-worker");
        answer["url"]!.GetValue<string>().ShouldBe($"/agents/{_session}");
    }

    [Fact]
    public async Task A_session_critterstack_has_never_seen_is_left_to_the_console_as_its_id()
    {
        var answer = await link($"s-{Guid.NewGuid():N}");

        answer["label"].ShouldBeNull();
        answer["url"].ShouldBeNull();
    }
}
