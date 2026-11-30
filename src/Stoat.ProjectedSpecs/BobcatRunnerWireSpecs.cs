using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Alba;
using Bobcat;
using Bobcat.Residency;
using Bobcat.Xunit;

namespace Stoat.ProjectedSpecs;

/// <summary>
/// The runner wire as Bobcat itself writes it — its own <see cref="CloudEvent"/>,
/// <see cref="RunnerRegistration"/> and <see cref="RunnerAcknowledgement"/> from the released
/// package, posted to Stoat. <c>RunnerWireHttpSpecs</c> spells the JSON by hand, which proves Stoat
/// reads what it thinks Bobcat sends; this proves it reads what Bobcat actually sends, and goes red
/// on a bump that changes it.
/// </summary>
[BobcatFeature("Bobcat Runner Wire"), BobcatScenario]
public class BobcatRunnerWireSpecs(SpecHost spec) : HostedSpec(spec)
{
    private readonly string _runnerId = $"bobcat-{Guid.NewGuid():N}";

    private async Task<HttpStatusCode> send<T>(string type, T data)
    {
        var json = CloudEvent.From(CloudEvent.SourceFor(_runnerId), type, data).ToJson();
        var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/cloudevents+json");
        using var response = await Host.Server.CreateClient().PostAsync(Bobcat.Residency.RunnerWire.EventsRoute, content);
        return response.StatusCode;
    }

    private async Task<JsonNode> command(string commandId)
        => JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync($"/api/runners/{_runnerId}"))!["commands"]!
            .AsArray().Single(c => c!["commandId"]!.GetValue<string>() == commandId)!;

    [Fact]
    public async Task A_busy_refusal_from_bobcat_puts_the_command_back_in_the_queue_and_any_other_settles_it()
    {
        // Given a runner registered with Bobcat's own registration
        (await send(Bobcat.Residency.RunnerWire.RegisteredType, new RunnerRegistration(
            _runnerId, $"/code/bobcat-wire-{Guid.NewGuid():N}", "main", "Calculator.Specs", "gherkin",
            [Bobcat.Residency.RunnerWire.ColdMode], ["Calculator/adds"]))).ShouldBe(HttpStatusCode.Accepted);

        // And two commands for it
        async Task<string> ask()
        {
            var response = await Host.Server.CreateClient().PostAsJsonAsync($"/api/runners/{_runnerId}/commands", new { specs = new[] { "Calculator/adds" } });
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["commandId"]!.GetValue<string>();
        }
        var first = await ask();
        var second = await ask();

        // When Bobcat refuses the first as busy — with a sentence Stoat has never seen
        (await send(Bobcat.Residency.RunnerWire.AcknowledgedType,
            new RunnerAcknowledgement(_runnerId, first, false, "occupied right now", RunnerRefusal.Busy))).ShouldBe(HttpStatusCode.Accepted);

        // Then it waits its turn again, because the KIND said busy (bobcat#400)
        (await command(first))["state"]!.GetValue<string>().ShouldBe("queued");

        // When Bobcat refuses the second as a spec it does not have
        (await send(Bobcat.Residency.RunnerWire.AcknowledgedType,
            new RunnerAcknowledgement(_runnerId, second, false, "not mine", RunnerRefusal.UnknownSpec))).ShouldBe(HttpStatusCode.Accepted);

        // Then that one is settled, with the runner's own words
        var refused = await command(second);
        refused["state"]!.GetValue<string>().ShouldBe("rejected");
        refused["reason"]!.GetValue<string>().ShouldBe("not mine");
    }
}
