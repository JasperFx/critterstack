using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using CritterStack.Hosting;
using CritterStack.Hosting.Setup;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// <c>GET /api/about</c>: the version and where the docs and release notes are. The About dialog reads it, and it is
/// the route <c>critterstack setup</c> asks to see whether a server answers.
/// </summary>
[BobcatFeature("About Http"), BobcatScenario]
public class AboutHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    [Fact]
    public async Task The_server_says_its_version_and_where_its_docs_and_release_notes_are()
    {
        // When anyone asks what this server is
        var about = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync("/api/about", TestContext.Current.CancellationToken))!.AsObject();

        // Then it says its version, and where the docs and the release notes are, and nothing else
        about["version"]!.GetValue<string>().ShouldBe(SetupCommand.ToolVersion());
        about["docs"]!.GetValue<string>().ShouldBe(AboutEndpoints.Docs);
        about["releaseNotes"]!.GetValue<string>().ShouldBe(AboutEndpoints.ReleaseNotes);
        about.Select(x => x.Key).ShouldBe(["version", "docs", "releaseNotes"], ignoreOrder: true);
    }

    [Fact]
    public async Task Setup_sees_a_server_that_answers()
    {
        // When setup asks whether a server answers at this address
        var client = Host.Server.CreateClient();
        var address = client.BaseAddress!.ToString();
        var probe = await SetupCommand.ProbeAsync(client, address);

        // Then it sees critterstack, not some other console holding the address
        probe.Coordination.ShouldBeTrue();
        probe.OtherConsole.ShouldBeFalse();
    }
}
