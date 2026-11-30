using System.Text.Json;
using Stoat.Console.Contracts;
using Stoat.Console.Runs;
using Wolverine.Http;

namespace Stoat.Console;

/// <summary>
/// The batch a publisher POSTs. Kept as the typed shape for the publisher side (the specs post it) and
/// for a consumer that knows every kind; the endpoint itself reads the body through
/// <see cref="IngestBatchReader"/>, which tolerates a record kind this console has no contract for.
/// </summary>
public record IngestBatch(MonitorEvent[] Events);

public record PingResponse(string Tool, string Version);

/// <summary>What <c>POST /api/ingest</c> answers (stoat#157): what it folded, and what it skipped and why.</summary>
public record IngestReceipt(int Accepted, int Skipped, string[] UnknownKinds, int Malformed);

/// <summary>The skipped-record counters since this console started (stoat#157).</summary>
public record IngestSkipsView(IReadOnlyDictionary<string, long> Unknown, long Malformed);

public static class IngestionEndpoint
{
    /// <summary>
    /// The publisher's liveness probe. A test run probes this once at startup (tight timeout)
    /// and disables its publisher for the whole run when nothing answers — the monitor being
    /// down must cost a run exactly one failed HTTP call.
    /// </summary>
    [WolverineGet("/api/ping")]
    public static PingResponse Ping()
        => new("bobcat",
            typeof(IngestionEndpoint).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    /// <summary>
    /// The single ingestion seam: a batch of MonitorEvents, folded into the registry and
    /// queued for the SignalR batch flush. Accepted (202) is deliberate — ingestion is
    /// fire-and-forget for the publisher, and nothing downstream of the queue can fail the POST.
    /// </summary>
    /// <remarks>
    /// The body is read here rather than bound as <c>MonitorEvent[]</c> (stoat#157): STJ's polymorphic
    /// binding of the whole array threw on the first record whose <c>type</c> it did not know, and the
    /// 400 took every known record in the batch with it. A newer Bobcat adds record kinds additively,
    /// and this console must keep reading the kinds it knows beside them. An unknown kind is skipped,
    /// counted (<see cref="IngestionSkips"/>) and said in the receipt, never fatal.
    /// </remarks>
    [WolverinePost("/api/ingest")]
    public static async Task<IResult> Ingest(
        HttpRequest request,
        [NotBody] MonitorRunRegistry registry,
        [NotBody] SignalRBatchAccumulator accumulator,
        [NotBody] IngestionSkips skips,
        [NotBody] ILogger<MonitorRunRegistry> logger)
    {
        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
        }
        catch (JsonException e)
        {
            return Results.BadRequest(new { errors = new[] { $"the batch is not JSON: {e.Message}" } });
        }

        using (document)
        {
            // A body with no "events" is the sender's error. A batch that says nothing is still a 400.
            if (IngestBatchReader.Read(document.RootElement) is not { } batch)
                return Results.BadRequest(new { errors = new[] { "a batch carries its events in \"events\"" } });

            foreach (var kind in skips.Record(batch))
                logger.LogWarning("Ingestion skipped a record kind this console has no contract for: '{Kind}' (a newer publisher?) — the records beside it were folded", kind);

            // Fold + archive synchronously (cheap local work), THEN queue for SignalR. Ordering
            // matters: the registry must never lag behind what a browser has already been shown.
            if (batch.Events.Length > 0)
            {
                registry.Record(batch.Events);
                accumulator.Enqueue(batch.Events);
            }

            return Results.Accepted(value: new IngestReceipt(batch.Events.Length, batch.Skipped, batch.Unknown.Distinct().ToArray(), batch.Malformed));
        }
    }

    /// <summary>What ingestion has skipped since this console started (stoat#157), by record kind.</summary>
    [WolverineGet("/api/ingest/skipped")]
    public static IngestSkipsView Skipped(IngestionSkips skips) => new(skips.Unknown, skips.Malformed);
}
