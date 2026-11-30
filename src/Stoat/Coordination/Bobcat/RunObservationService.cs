using Stoat.Console.Runs;
using Stoat.Coordination.Live;

namespace Stoat.Coordination.Bobcat;

/// <summary>
/// Sweeps run observations when the console's registry says something changed, instead of on a
/// clock. Replaces <see cref="BobcatPollingService"/> wherever the console is composed into this
/// host.
/// </summary>
/// <remarks>
/// <para>
/// The poll was never about time; it was about not being able to see inside another process.
/// Bobcat was a separate MIT application, so "has a run changed?" could only be answered by
/// asking it. After the fold the answer arrives as an event on the very object holding the runs,
/// and a 15-second timer is just latency plus wasted folds — a box with no suite running swept
/// 5,760 times a day to discover nothing.
/// </para>
/// <para>
/// A pulse is a hint, not a payload, exactly as with
/// <see cref="CoordinationChangeSignal"/>: the sweep re-derives from the registry, so a spurious
/// pulse costs one fold and a missed one costs at most a backstop interval. Change detection
/// still lives where it always did — <c>ObservationHandler</c> appends only when the observation
/// differs — so sweeping more often than the data changes writes nothing.
/// </para>
/// <para>
/// The backstop tick stays and is deliberately slow (default 5 minutes,
/// <c>Stoat:RunObservationBackstopSeconds</c>). It is not the mechanism; it covers the one thing
/// an ingestion-driven signal cannot see — a run going <b>orphaned</b>, which is the absence of
/// events rather than the arrival of one, and therefore never pulses.
/// </para>
/// </remarks>
public sealed class RunObservationService : BackgroundService
{
    private readonly BobcatPoller _poller;
    private readonly MonitorRunRegistry _registry;
    private readonly CoordinationChangeSignal _ingested = new();
    private readonly TimeSpan _backstop;
    private readonly ILogger<RunObservationService> _logger;

    public RunObservationService(
        BobcatPoller poller, MonitorRunRegistry registry,
        IConfiguration configuration, ILogger<RunObservationService> logger)
    {
        _poller = poller;
        _registry = registry;
        _logger = logger;
        _backstop = TimeSpan.FromSeconds(
            configuration.GetValue("Stoat:RunObservationBackstopSeconds", 300d));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Subscribe BEFORE the first sweep, or a batch landing between the two is only picked up
        // by the backstop.
        _registry.Changed += onChanged;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Taken before the sweep, so a change arriving DURING it still wakes the next
                // one — the same ordering rule CoordinationChangeSignal.Changed documents.
                var changed = _ingested.Changed;

                try
                {
                    await _poller.SweepAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Run observation sweep failed");
                }

                try
                {
                    await CoordinationChangeSignal.WaitAsync(changed, _backstop, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            _registry.Changed -= onChanged;
        }
    }

    // Must not throw: this runs on the ingestion path, inside MonitorRunRegistry.Record's caller.
    private void onChanged()
    {
        try
        {
            _ingested.Pulse();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to pulse the run-observation signal");
        }
    }
}
