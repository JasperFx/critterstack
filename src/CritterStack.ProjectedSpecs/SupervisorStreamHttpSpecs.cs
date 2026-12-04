using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Bobcat;
using Bobcat.Xunit;
using Microsoft.Extensions.DependencyInjection;
using CritterStack.Coordination.Supervisor;

namespace CritterStack.ProjectedSpecs;

/// <summary>
/// The supervisor stream over HTTP (critterstack#8): Server-Sent Events that resume after <c>Last-Event-ID</c>, the JSON long-poll
/// beside it, and the REST twin of <c>assert_observation</c>. In process: no port is bound.
/// </summary>
[BobcatFeature("Supervisor Stream Http"), BobcatScenario]
public class SupervisorStreamHttpSpecs(SpecHost spec) : HostedSpec(spec)
{
    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private SupervisorLog log => Host.Services.GetRequiredService<SupervisorLog>();

    private static SupervisorEvent fact(string summary) => new() { Kind = SupervisorKinds.NodeStatus, At = DateTimeOffset.UtcNow, Summary = summary };

    /// <summary>Read SSE frames until <paramref name="count"/> have come, then hang up.</summary>
    private async Task<IReadOnlyList<(string Id, string Event, JsonNode Data)>> frames(HttpRequestMessage request, int count)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await Host.Server.CreateClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");

        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(body);
        var read = new List<(string, string, JsonNode)>();
        string? id = null, kind = null, data = null;
        while (read.Count < count && await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("id: ")) id = line[4..];
            else if (line.StartsWith("event: ")) kind = line[7..];
            else if (line.StartsWith("data: ")) data = line[6..];
            else if (line.Length == 0 && data is not null)
            {
                read.Add((id!, kind!, JsonNode.Parse(data)!));
                (id, kind, data) = (null, null, null);
            }
        }

        return read;
    }

    [Fact]
    public async Task A_program_resumes_the_stream_after_the_last_event_it_saw()
    {
        // Given three events on the stream, of which a program saw the first
        var stored = await log.AppendAsync([fact("one"), fact("two"), fact("three")], null, ct);

        // When it reconnects with the first one's id as Last-Event-ID
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/events/stream");
        request.Headers.Add("Last-Event-ID", stored[0].Id);
        var received = await frames(request, 2);

        // Then it gets the two after it, each with its own id to resume from, and nothing it already had
        received.Select(x => x.Data["summary"]!.GetValue<string>()).ShouldBe(["two", "three"]);
        received.Select(x => x.Event).ShouldBe([SupervisorTypes.Activity, SupervisorTypes.Activity]);
        received.Select(x => x.Id).ShouldBe([stored[1].Id, stored[2].Id]);
        received[0].Data["v"]!.GetValue<int>().ShouldBe(SupervisorLog.ContractVersion);
    }

    [Fact]
    public async Task A_program_with_no_cursor_starts_with_the_present()
    {
        // When a program connects with nothing to resume from
        var received = await frames(new HttpRequestMessage(HttpMethod.Get, "/api/events/stream"), 1);

        // Then the first thing it is sent is a snapshot of the present
        received.Single().Event.ShouldBe(SupervisorTypes.Snapshot);
        received.Single().Data["kind"]!.GetValue<string>().ShouldBe(SupervisorKinds.Snapshot);
    }

    [Fact]
    public async Task The_long_poll_answers_with_the_events_after_a_cursor_and_refuses_one_it_cannot_read()
    {
        // Given an event a program saw, and one it did not
        var stored = await log.AppendAsync([fact("seen"), fact("new")], null, ct);

        // When it asks for what came after the one it saw
        var page = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync($"/api/events?since={stored[0].Id}", ct))!;

        // Then it gets the new one and the cursor to pass next
        page["events"]!.AsArray().Select(x => x!["summary"]!.GetValue<string>()).ShouldBe(["new"]);
        page["cursor"]!.GetValue<string>().ShouldBe(stored[1].Id);

        // And a cursor that is not one is refused
        (await Host.Server.CreateClient().GetAsync("/api/events?since=yesterday", ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_supervisor_asserts_a_merge_over_rest()
    {
        // When a supervisor asserts a merge the sweep has not seen
        var client = Host.Server.CreateClient();
        var response = await client.PostAsJsonAsync("/api/observations/asserted",
            new { kind = AssertedKinds.PrMerged, subject = "JasperFx/bobcat#7", by = "supervisor" }, ct);

        // Then it is recorded as pending, with who said it
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        answer["recorded"]!.GetValue<bool>().ShouldBeTrue();
        answer["assertion"]!["state"]!.GetValue<string>().ShouldBe(AssertionStates.Pending);
        answer["assertion"]!["by"]!.GetValue<string>().ShouldBe("supervisor");

        // And one with no readable subject is refused
        (await client.PostAsJsonAsync("/api/observations/asserted", new { kind = AssertedKinds.PrMerged, subject = "bobcat", by = "supervisor" }, ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private SupervisorEvent activity(string session, params SupervisorNode[] nodes) => log.Publish(new SupervisorEvent
    {
        Kind = SupervisorKinds.SessionActivity, At = DateTimeOffset.UtcNow, Source = SupervisorFilter.SessionSource, Session = session,
        Nodes = nodes, State = "active", Summary = $"session {session} was active"
    }, $"session/{session}");

    [Fact]
    public async Task A_program_following_one_plan_hears_only_the_sessions_working_on_it()
    {
        // Given two sessions active on the machine, one holding a claim on a node of the plan and one on nothing of it
        var cursor = (await log.ReadAsync(null, 100, ct)).Cursor;
        activity("claimer", new SupervisorNode("plan-a", "fix"));
        activity("bystander");
        // and then an event about no node, which every plan's reader still gets
        var marker = log.Publish(new SupervisorEvent { Kind = SupervisorKinds.SweepThrottled, At = DateTimeOffset.UtcNow, Source = "github", Summary = "marker" });

        // When a program follows plan-a's stream from before them
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/events/stream?plan=plan-a");
        request.Headers.Add("Last-Event-ID", cursor);
        var received = await frames(request, 2);

        // Then it hears the claimer and the marker, and never the bystander
        received.Select(x => x.Data["session"]?.GetValue<string>() ?? x.Data["summary"]!.GetValue<string>()).ShouldBe(["claimer", "marker"]);
        received[1].Id.ShouldBe(marker.Id);

        // And the long poll filters the same way
        var page = JsonNode.Parse(await Host.Server.CreateClient().GetStringAsync($"/api/events?since={cursor}&plan=plan-a", ct))!;
        page["events"]!.AsArray().Select(x => x!["session"]?.GetValue<string>() ?? x["summary"]!.GetValue<string>()).ShouldBe(["claimer", "marker"]);
    }
}

