using System.Text;
using System.Text.Json;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;

namespace Stoat.Coordination.Runs;

/// <summary>
/// Feeds <see cref="RunRows"/> from each <c>POST /api/ingest</c> batch, before Bobcat.Ui's endpoint folds it: the body
/// is read with Bobcat.Ui's own public wire records and rewound, so the endpoint reads exactly what was sent. A body that
/// does not parse is left to the endpoint, which refuses it.
/// </summary>
public static class RunRowsIngestTap
{
    /// <summary>The route Bobcat publishers post their events to.</summary>
    public const string IngestRoute = "/api/ingest";

    // The wire's own reading: camelCase members, the "type" discriminator on MonitorEvent.
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private sealed record Batch(MonitorEvent?[]? Events);

    /// <summary>Tap the ingest route. Before the endpoints, after the request guard.</summary>
    public static IApplicationBuilder UseRunRowsIngestTap(this IApplicationBuilder app)
    {
        var rows = app.ApplicationServices.GetRequiredService<RunRows>();

        return app.Use(async (context, next) =>
        {
            if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.Equals(IngestRoute, StringComparison.OrdinalIgnoreCase))
            {
                context.Request.EnableBuffering();
                try
                {
                    var batch = await JsonSerializer.DeserializeAsync<Batch>(context.Request.Body, Wire, context.RequestAborted);
                    if (batch?.Events is { } events) rows.Observe(events);
                }
                catch (JsonException)
                {
                    // Not a batch this build can read: the endpoint says why.
                }
                catch (NotSupportedException)
                {
                    // An event kind this build has no record for: the endpoint says why.
                }
                finally
                {
                    context.Request.Body.Position = 0;
                }
            }

            await next(context);
        });
    }

    /// <summary>The events of one run's NDJSON archive; a line this build cannot read is skipped.</summary>
    public static IEnumerable<MonitorEvent> ReadArchive(byte[] archive)
    {
        foreach (var line in Encoding.UTF8.GetString(archive).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            MonitorEvent? read;
            try
            {
                read = JsonSerializer.Deserialize<MonitorEvent>(line, Wire);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                continue;
            }

            if (read is not null) yield return read;
        }
    }
}

/// <summary>
/// Rebuilds <see cref="RunRows"/> at start from every run the console holds, through the registry's public archive read,
/// and forgets a run once the console lets it go. Registered before the run observation sweep, so its first sweep
/// already folds rows under their methods.
/// </summary>
public sealed class RunRowsReplay : IHostedService
{
    private readonly MonitorRunRegistry _registry;
    private readonly RunRows _rows;
    private readonly ILogger<RunRowsReplay> _logger;
    private readonly object _gate = new();
    private HashSet<Guid> _held = [];

    public RunRowsReplay(MonitorRunRegistry registry, RunRows rows, ILogger<RunRowsReplay> logger)
    {
        _registry = registry;
        _rows = rows;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var run in _registry.All())
        {
            try
            {
                if (_registry.ReadArchive(run.RunId) is { } archive) _rows.Observe(RunRowsIngestTap.ReadArchive(archive));
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Could not read run {RunId}'s archive for its theory rows", run.RunId);
            }
        }

        lock (_gate) _held = _registry.ReadAll(all => all.Select(x => x.RunId).ToHashSet());
        _registry.Changed += forgetGone;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _registry.Changed -= forgetGone;
        return Task.CompletedTask;
    }

    // Must not throw: it runs on the ingestion path. Only a run the console HELD and no longer does is forgotten: the tap
    // sees a new run's first batch before the registry does, so "not held yet" is not "gone".
    private void forgetGone()
    {
        try
        {
            var held = _registry.ReadAll(all => all.Select(x => x.RunId).ToHashSet());
            lock (_gate)
            {
                foreach (var gone in _held.Where(x => !held.Contains(x))) _rows.Forget(gone);
                _held = held;
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to forget the rows of runs the console let go");
        }
    }
}
