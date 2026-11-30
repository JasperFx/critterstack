using Stoat.Console.EventModel;
using Stoat.Console.Hosting;
using Stoat.Console.Runs;

namespace Stoat.Console;

/// <summary>
/// Everything the run console needs registered, in one place, so the Stoat host and the
/// standalone <c>stoat-console</c> tool compose the SAME console rather than two drifting copies
/// of its wiring.
/// </summary>
/// <remarks>
/// <para>
/// This extraction IS the fold. The console was a second web host — its own Wolverine, its own
/// SignalR hub, its own MCP endpoint, its own port — and two Wolverine hosts on one dev box was
/// the cost of the original split, not a design. Stoat's host now calls
/// <see cref="AddStoatConsole"/> and serves the console's whole API surface itself.
/// </para>
/// <para>
/// The standalone entry point is deliberately kept for now and calls these same methods, because
/// <c>Stoat.Console.Specs</c> boots it over Alba's TestServer. Retiring the shell means moving
/// that harness onto Stoat's <c>Program</c>, which brings the coordination store and the pollers
/// into the viewer's spec run — a real change to 33 scenarios, and not one to make in the same
/// step as the fold.
/// </para>
/// <para>
/// ⚠️ Not registered here: <see cref="IdleShutdownService"/>. See <see cref="AddStoatConsole"/>.
/// </para>
/// </remarks>
public static class ConsoleComposition
{
    /// <summary>
    /// Registers the run registry, the Event Model store, the SignalR batch accumulator and the
    /// activity counter. Idempotent registration is NOT attempted — call it once.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">Read for the <c>Monitor:*</c> keys.</param>
    /// <param name="idleShutdown">
    /// Whether to arm the idle ceiling. <b>False in the Stoat host, and that is a decision rather
    /// than an omission.</b> The ceiling exists because a detached <c>bobcat run</c> was found
    /// alive 20h52m after its session ended, wedged on a port the next repository's gate wanted
    /// (issue #200) — a console nobody owned outliving its session. The Stoat host is a
    /// coordination server that is MEANT to outlive every session on the box: agents park on its
    /// await tools, pollers sweep on their own intervals, and a plan's status has to be there when
    /// somebody asks. Stopping it because no test run published for two hours would take the
    /// coordinator down with the viewer. The standalone tool keeps the ceiling, because there the
    /// original failure is still reachable.
    /// </param>
    public static IServiceCollection AddStoatConsole(
        this IServiceCollection services, IConfiguration configuration, bool idleShutdown)
    {
        // The console's memory + on-disk NDJSON archive. Singleton so ingestion, exports, and the
        // UI's run list all see one registry; disposal closes the archive writers.
        // Two retention knobs, deliberately separate: RetentionDays bounds the ARCHIVE by age (and
        // is the only setting that ever deletes anything), RetentionRuns bounds the BOARD by count
        // and only ever ejects. See MonitorRunRegistry for why the count is per suite.
        var retentionDays = configuration.GetValue<double?>("Monitor:RetentionDays");

        // The one place a local path becomes a canonical owner/name (stoat#64) — shared by the run
        // registry and the session source, so a run and an agent in the same checkout agree.
        var identity = new Repositories.GitRepositoryIdentity();
        services.AddSingleton<Repositories.IRepositoryIdentity>(identity);

        services.AddSingleton(new MonitorRunRegistry(
            configuration["Monitor:DataPath"],
            retentionDays is { } days ? TimeSpan.FromDays(days) : null,
            configuration.GetValue<int?>("Monitor:RetentionRuns"),
            identity));

        // The current Event Model descriptor (issue #108) — one document per source beside the run
        // archives, pushed over PUT /api/event-model/{source}, merged on GET.
        // Stoat:EventModelStaleAfterDays (stoat#92): how far a half may fall behind a sibling before it is flagged.
        services.AddSingleton(sp =>
            new EventModelStore(sp.GetRequiredService<MonitorRunRegistry>().DataPath,
                configuration.GetValue<double?>("Stoat:EventModelStaleAfterDays") is { } staleDays ? TimeSpan.FromDays(staleDays) : null));

        // The Event Model tools' warnings (stoat#91): the latest report per source, and a person's dismissals.
        services.AddSingleton(sp =>
            new ModelWarningStore(sp.GetRequiredService<MonitorRunRegistry>().DataPath));

        // What ingestion skipped, by record kind (stoat#157): a newer publisher's kinds are counted, never fatal.
        services.AddSingleton<IngestionSkips>();

        // One instance wears both hats: the ingestion endpoint's queue and the hosted 100ms flush.
        services.AddSingleton<SignalRBatchAccumulator>();
        services.AddHostedService(sp => sp.GetRequiredService<SignalRBatchAccumulator>());
        services.AddHostedService<ArchiveRetentionService>();

        services.AddSingleton<ConsoleActivity>();
        if (idleShutdown) services.AddHostedService<IdleShutdownService>();

        return services;
    }

    /// <summary>
    /// Counts every in-flight request for the activity signal. First in the pipeline, so the SPA,
    /// <c>/api/ingest</c>, the SignalR hub and the MCP surface all count. A WebSocket is one
    /// request that never completes, which is how an open dashboard keeps the ceiling from
    /// starting. With the ceiling disarmed nothing reads the counter, and the middleware is two
    /// interlocked increments per request — kept rather than made conditional so the standalone
    /// tool and the folded host run the identical pipeline.
    /// </summary>
    public static WebApplication UseStoatConsoleActivity(this WebApplication app)
    {
        var activity = app.Services.GetRequiredService<ConsoleActivity>();
        app.Use(async (context, next) =>
        {
            activity.Began();
            try
            {
                await next(context);
            }
            finally
            {
                activity.Ended();
            }
        });

        return app;
    }
}
