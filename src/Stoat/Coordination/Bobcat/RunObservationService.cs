using Bobcat.Ui.Runs;
using Stoat.Coordination.Live;

namespace Stoat.Coordination.Bobcat;

/// <summary>
/// When the next run sweep is due (critterstack#21): the pure half of <see cref="RunObservationService"/>.
/// </summary>
public static class RunSweepCadence
{
    /// <summary>The default for <c>CritterStack:RunObservationWindowSeconds</c>.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(3);

    /// <summary>The default for <c>CritterStack:RunObservationBackstopSeconds</c>.</summary>
    public static readonly TimeSpan DefaultBackstop = TimeSpan.FromMinutes(5);

    /// <summary>
    /// When to sweep next, given when the last sweep ended and what has happened since.
    /// </summary>
    /// <param name="lastSweep">When the last sweep ENDED, so a sweep slower than the window still leaves the box a window
    /// between two of them.</param>
    /// <param name="ingested">Some batch has arrived since the last sweep.</param>
    /// <param name="settled">Some run has finished or been orphaned since the last sweep: a gate's verdict, which a person
    /// or an agent is waiting on, so it is swept at once.</param>
    /// <param name="window">At most one sweep per window while batches arrive, the first at once when the box was quiet
    /// for a window.</param>
    /// <param name="backstop">With nothing ingested, the next sweep anyway.</param>
    public static DateTimeOffset Due(DateTimeOffset lastSweep, bool ingested, bool settled, TimeSpan window, TimeSpan backstop)
    {
        if (settled) return DateTimeOffset.MinValue;
        return lastSweep + (ingested ? window : backstop);
    }
}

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
/// ⚠️ <b>Coalesced</b> (critterstack#21). Bobcat.Ui pulses after EVERY ingested batch, and a sweep reads the whole board: with
/// three gates publishing, sweeping on each pulse was 2.3 sweeps a second and 44% of the server's busy CPU. So while batches
/// arrive the sweep runs at most once per window (default 3 seconds, <c>CritterStack:RunObservationWindowSeconds</c>), the
/// first at once when the box was quiet for a window, and the last batch of a burst is always swept: a pulse during the wait
/// or the sweep keeps the next one due. A batch that FINISHES a run (or a pass that orphans one) is swept at once, since a gate's
/// verdict is what a person or an agent is waiting on; <c>Changed</c> says nothing about the batch (JasperFx/bobcat#887), so
/// that is told by comparing the runs that are over with those that were at the last sweep, a read with no scenarios in it.
/// Nothing visible waits on the window for progress: live progress is the registry's, read per load (<c>LiveRunCache</c>),
/// and a node's run activity has its own watcher (<c>NodeRunActivityService</c>).
/// </para>
/// <para>
/// The backstop tick stays and is deliberately slow (default 5 minutes,
/// <c>CritterStack:RunObservationBackstopSeconds</c>). It is not the mechanism; it covers whatever a pulse missed. (A run going
/// orphaned pulses since bobcat#784, through <c>MonitorRunRegistry.SweepOrphans</c>.)
/// </para>
/// </remarks>
public sealed class RunObservationService : BackgroundService
{
    private readonly Func<CancellationToken, Task> _sweep;
    private readonly MonitorRunRegistry _registry;
    private readonly CoordinationChangeSignal _ingested = new();
    private readonly TimeSpan _window;
    private readonly TimeSpan _backstop;
    private readonly TimeProvider _time;
    private readonly ILogger<RunObservationService> _logger;

    public RunObservationService(
        BobcatPoller poller, MonitorRunRegistry registry,
        IConfiguration configuration, ILogger<RunObservationService> logger)
        : this(poller.SweepAsync, registry, configuration, logger, TimeProvider.System)
    {
    }

    /// <summary>The sweep and the clock as seams, for the tests.</summary>
    internal RunObservationService(
        Func<CancellationToken, Task> sweep, MonitorRunRegistry registry,
        IConfiguration configuration, ILogger<RunObservationService> logger, TimeProvider time)
    {
        _sweep = sweep;
        _registry = registry;
        _logger = logger;
        _time = time;
        _window = TimeSpan.FromSeconds(
            configuration.GetValue("Stoat:RunObservationWindowSeconds", RunSweepCadence.DefaultWindow.TotalSeconds));
        _backstop = TimeSpan.FromSeconds(
            configuration.GetValue("Stoat:RunObservationBackstopSeconds", RunSweepCadence.DefaultBackstop.TotalSeconds));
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
                // one — the same ordering rule CoordinationChangeSignal.Changed documents. The runs
                // already over are read before it too: one finishing in between costs an extra
                // sweep, never a missed one.
                var changed = _ingested.Changed;
                var settledAtSweep = settledRuns();

                try
                {
                    await _sweep(stoppingToken);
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
                    await waitForDueAsync(changed, settledAtSweep, _time.GetUtcNow(), stoppingToken);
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

    // Returns when the next sweep is due: a run settled, a window passed since some batch arrived, or the backstop.
    private async Task waitForDueAsync(Task changed, IReadOnlySet<(Guid RunId, bool Finished)>? settledAtSweep, DateTimeOffset lastSweep,
        CancellationToken ct)
    {
        var ingested = false;
        var settled = false;

        while (true)
        {
            if (changed.IsCompleted)
            {
                ingested = true;

                // Re-armed BEFORE reading the registry, for the same ordering rule as above.
                changed = _ingested.Changed;
                if (!settled) settled = settledSince(settledAtSweep);
            }

            var wait = RunSweepCadence.Due(lastSweep, ingested, settled, _window, _backstop) - _time.GetUtcNow();
            if (wait <= TimeSpan.Zero) return;

            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(wait, _time, timer.Token);
            await Task.WhenAny(changed, delay);
            timer.Cancel();
            ct.ThrowIfCancellationRequested();
        }
    }

    private IReadOnlySet<(Guid RunId, bool Finished)>? settledRuns()
    {
        try
        {
            return LocalRunsClient.SettledRuns(_registry);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not read which runs are over");
            return null;
        }
    }

    // A run over now that was not at the last sweep. Unreadable reads as settled: an early sweep costs one fold.
    private bool settledSince(IReadOnlySet<(Guid RunId, bool Finished)>? before)
    {
        if (before is null || settledRuns() is not { } now) return true;
        foreach (var id in now)
        {
            if (!before.Contains(id)) return true;
        }

        return false;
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
