using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Shouldly;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runners;
using Wolverine;
using Wolverine.Runtime;
using Wolverine.Runtime.Handlers;
using Wolverine.Runtime.Interop;
using Wolverine.Util;

namespace Stoat.Tests;

/// <summary>
/// stoat#84 — can Stoat speak the runner wire (#79) as CloudEvents through Wolverine's own
/// <see cref="CloudEventsMapper"/>? Each test is one question the spike had to answer, against a
/// real Stoat host's handler graph. Findings are written up on the issue.
/// </summary>
/// <remarks>
/// Since stoat#77 these run against the REAL wire types (<c>Coordination/Runners/RunnerWire.cs</c>),
/// so they are also the contract tests for the CloudEvent shapes Bobcat mirrors. The spike first used
/// stand-in types with the same aliases, and Wolverine refused the second registration of an alias
/// once the real handlers existed — a guard worth knowing about: two types can never claim one
/// CloudEvents <c>type</c>.
/// </remarks>
public class CloudEventsWireSpikeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    // What the wire needs from the serializer: camelCase like the rest of Stoat's JSON, and null
    // attributes left out — CloudEvents has no use for "tenantid": null.
    private static readonly JsonSerializerOptions wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async ValueTask InitializeAsync()
    {
        _host = await StoatHost.StartAsync("cloudevents");

        // Each wire type is known to the handler graph because RunnerWireHandler handles it — the
        // table the mapper resolves a CloudEvents `type` in.
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    // The graph is public on the concrete WolverineRuntime only, not on IWolverineRuntime — a
    // production endpoint would take WolverineRuntime (or the graph) from the container the same way.
    private HandlerGraph handlers => ((WolverineRuntime)_host.Runtime).Handlers;

    private CloudEventsMapper mapper() => new(handlers, wire);

    [Fact]
    public void a_message_identity_is_the_cloudevent_type_bobcat_mirrors()
    {
        typeof(RunnerRegistered).ToMessageTypeName().ShouldBe("bobcat.runner.registered");
        typeof(RunSpecsCommand).ToMessageTypeName().ShouldBe("stoat.runner.command.run");
    }

    [Fact]
    public void inbound_a_hand_written_cloudevent_from_bobcat_becomes_the_typed_message()
    {
        // Exactly what a dependency-free Bobcat would POST: plain JSON, structured mode.
        const string json =
            """
            {
              "specversion": "1.0",
              "id": "6f1c7a64-1b1e-4c55-9d1a-2f5b8e0a9c11",
              "source": "bobcat/runner/r-1",
              "type": "bobcat.runner.registered",
              "time": "2026-10-02T15:04:05Z",
              "datacontenttype": "application/json",
              "data": { "runnerId": "r-1", "repository": "/code/stoat", "branch": "main", "lane": "gherkin",
                        "specs": ["Node Claims/Claiming an unclaimed node grants the agent a lease"] }
            }
            """;

        var envelope = new Envelope();
        mapper().MapIncoming(envelope, json);

        var registered = envelope.Message.ShouldBeOfType<RunnerRegistered>();
        registered.RunnerId.ShouldBe("r-1");
        registered.Specs.ShouldHaveSingleItem();
        envelope.Id.ShouldBe(Guid.Parse("6f1c7a64-1b1e-4c55-9d1a-2f5b8e0a9c11"));
        envelope.Source.ShouldBe("bobcat/runner/r-1");
        envelope.SentAt.ShouldBe(DateTimeOffset.Parse("2026-10-02T15:04:05Z"));
    }

    [Fact]
    public void inbound_an_id_that_is_not_a_guid_is_silently_replaced()
    {
        // CloudEvents allows any string id; Wolverine's envelope id is a Guid, and the mapper mints
        // a new one rather than refusing. So an ack must name its command in DATA, never rely on
        // the event id surviving — or Bobcat must only ever send GUID ids.
        var envelope = new Envelope();
        mapper().MapIncoming(envelope, """
            { "specversion": "1.0", "id": "ack-7", "source": "bobcat", "type": "bobcat.runner.command.acknowledged",
              "data": { "runnerId": "r-1", "commandId": "6f1c7a64-1b1e-4c55-9d1a-2f5b8e0a9c11", "accepted": true } }
            """);

        envelope.Id.ToString().ShouldNotBe("ack-7");
        envelope.Message.ShouldBeOfType<RunnerCommandAcknowledged>().CommandId
            .ShouldBe(Guid.Parse("6f1c7a64-1b1e-4c55-9d1a-2f5b8e0a9c11"));
    }

    [Fact]
    public void outbound_a_command_writes_as_a_structured_cloudevent_on_one_line_for_sse()
    {
        var commandId = Guid.NewGuid();
        var envelope = new Envelope
        {
            Id = commandId,
            Message = new RunSpecsCommand(commandId, ["Calculator/divides"], "cold"),
            MessageType = typeof(RunSpecsCommand).ToMessageTypeName(),
            Source = "stoat",
            SentAt = DateTimeOffset.Parse("2026-10-02T15:04:05Z"),
        };

        var json = mapper().WriteToString(envelope);

        // An SSE `data:` field is one line; unindented JSON is, so no re-framing is needed.
        json.ShouldNotContain("\n");

        var node = JsonNode.Parse(json)!;
        node["specversion"]!.GetValue<string>().ShouldBe("1.0");
        node["type"]!.GetValue<string>().ShouldBe("stoat.runner.command.run");
        node["id"]!.GetValue<string>().ShouldBe(commandId.ToString());
        node["source"]!.GetValue<string>().ShouldBe("stoat");
        node["data"]!["specs"]![0]!.GetValue<string>().ShouldBe("Calculator/divides");
        node["data"]!["mode"]!.GetValue<string>().ShouldBe("cold");

        // With WhenWritingNull the unused Wolverine extension attributes are left out entirely.
        node.AsObject().Select(x => x.Key).ShouldNotContain("tenantid");
        node.AsObject().Select(x => x.Key).ShouldNotContain("traceparent");
    }

    [Fact]
    public void outbound_without_ignoring_nulls_the_envelope_carries_wolverines_empty_extensions()
    {
        // The default options would put "topic", "tenantid", "traceid", "tracestate" and
        // "traceparent" on the wire as nulls — legal, but noise every Bobcat reader has to skip.
        var envelope = new Envelope
        {
            Id = Guid.NewGuid(),
            Message = new RunSpecsCommand(Guid.NewGuid(), ["a/b"], "cold"),
            MessageType = typeof(RunSpecsCommand).ToMessageTypeName(),
            Source = "stoat",
        };

        var json = new CloudEventsMapper(handlers, new JsonSerializerOptions(JsonSerializerDefaults.Web)).WriteToString(envelope);

        JsonNode.Parse(json)!.AsObject().Select(x => x.Key).ShouldContain("tenantid");
    }

    [Fact]
    public void the_generic_transport_route_would_let_any_cloudevent_invoke_any_stoat_command()
    {
        // ⚠️ The finding that rules out MapWolverineHttpTransportEndpoints on Stoat's ports: its
        // /invoke resolves a CloudEvent's `type` against EVERY handled message type, then invokes
        // the handler. Here an unauthenticated runner-shaped POST names ArchivePlan — and resolves.
        // Mounted on localhost, any local page or process could archive plans. The runner wire must
        // map through an ALLOWLIST of its own types instead.
        var envelope = new Envelope();
        mapper().MapIncoming(envelope, $$"""
            { "specversion": "1.0", "id": "{{Guid.NewGuid()}}", "source": "anyone",
              "type": "{{typeof(ArchivePlan).ToMessageTypeName()}}",
              "data": { "slug": "everything", "by": "a-stranger" } }
            """);

        envelope.Message.ShouldBeOfType<ArchivePlan>().Slug.ShouldBe("everything");
    }

    [Fact]
    public async Task the_stream_can_be_written_with_the_frameworks_own_server_sent_events_result()
    {
        // .NET 10 ships TypedResults.ServerSentEvents: Stoat writes the stream with no hand-rolled
        // framing. The CloudEvent goes in `data`, its id in the SSE `id` (what Last-Event-ID
        // resumes from), its type in `event`.
        var commandId = Guid.NewGuid();
        var envelope = new Envelope
        {
            Id = commandId,
            Message = new RunSpecsCommand(commandId, ["Calculator/divides"], "warm"),
            MessageType = typeof(RunSpecsCommand).ToMessageTypeName(),
            Source = "stoat",
        };

        var items = new[]
        {
            new System.Net.ServerSentEvents.SseItem<string>(mapper().WriteToString(envelope), envelope.MessageType)
            {
                EventId = commandId.ToString()
            }
        };

        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            RequestServices = _host.Services
        };
        var body = new MemoryStream();
        context.Response.Body = body;

        await Microsoft.AspNetCore.Http.TypedResults.ServerSentEvents(items.ToAsyncEnumerable()).ExecuteAsync(context);

        context.Response.ContentType.ShouldBe("text/event-stream");
        var text = System.Text.Encoding.UTF8.GetString(body.ToArray());
        text.ShouldContain("event: stoat.runner.command.run\n");
        text.ShouldContain($"id: {commandId}\n");
        text.ShouldContain("data: {\"");
        text.ShouldEndWith("\n\n");
    }
}
