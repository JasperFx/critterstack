using System.Net;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Bobcat.Ui;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// <c>GET /api/ping</c>: the probe a Bobcat publisher makes once before a run, disabling itself for
/// the whole run when nothing answers. It is part of the run monitor Bobcat publishes to.
/// </summary>
[BobcatFeature("Monitor Ping"), BobcatScenario]
public class MonitorPingHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private async Task<JsonNode> ping()
    {
        var response = await Host.Server.CreateClient().GetAsync("/api/ping");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    [Fact]
    public async Task A_publisher_probing_the_monitor_is_answered_as_bobcat_with_the_monitors_version()
    {
        // When a publisher probes the monitor
        var answer = await ping();

        // Then it is answered as the monitor it expects
        answer["tool"]!.GetValue<string>().ShouldBe("bobcat");

        // And with the version of the monitor answering, in three parts
        var version = answer["version"]!.GetValue<string>();
        version.ShouldBe(typeof(IngestionEndpoint).Assembly.GetName().Version!.ToString(3));
        version.Split('.').Length.ShouldBe(3);
    }
}
