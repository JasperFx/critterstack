using Bobcat.Ui.Runs;
using CritterStack.Coordination.Live;

namespace CritterStack.Coordination.Bobcat;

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
/// verdict is what a person or an agent is waiting on; <c>RunsChanged</c> names the runs a batch finished and the ones the
/// orphan sweep orphaned (JasperFx/bobcat#887). Nothing visible waits on the window for progress: live progress is the
/// registry's, read per load (<c>LiveRunCache</c>), and a node's run activity has its own watcher (<c>NodeRunActivityService</c>).
/// </para>
/// <para>
/// ⚠️ <b>Incremental</b> (critterstack#21, fix 2). Every batch's <c>RunsChanged</c> names the runs it touched; the service
/// gathers them between sweeps (whatever the window coalesced) and hands them to the sweep, which reads and re-folds only those
/// runs (<see cref="BobcatPoller.SweepAsync(IReadOnlySet{Guid}, CancellationToken)"/>, <see cref="RunBoardFold"/>). The first
/// sweep, the sweep after one that failed and the backstop's read the whole board, so nothing the events missed can drift.
/// </para>
/// <para>
/// The backstop tick stays and is deliberately slow (default 5 minutes,
/// <c>CritterStack:RunObservationBackstopSeconds</c>). It is not the mechanism; it covers whatever a pulse missed, and it is
/// a full reconciliation. (A run going orphaned pulses since bobcat#784, through <c>MonitorRunRegistry.SweepOrphans</c>.)
/// </para>
/// </remarks>
public sealed class RunObservationService : BackgroundService
{
    private readonly Func<IReadOnlySet<Guid>?, CancellationToken, Task> _sweep;
    private readonly MonitorRunRegistry _registry;
    private readonly CoordinationChangeSignal _ingested = new();
    private readonly TimeSpan _window;
    private readonly TimeSpan _backstop;
    private readonly TimeProvider _time;
    private readonly ILogger<RunObservationService> _logger;

    // What the batches since the last sweep touched, and whether one of them settled a run: written by RunsChanged on the
    // ingestion path, taken by the sweep loop.
    private readonly Lock _gate = new();
    private HashSet<Guid> _touched = [];
    private bool _settled;

    public RunObservationService(
        BobcatPoller poller, MonitorRunRegistry registry,
        IConfiguration configuration, ILogger<RunObservationService> logger)
        : this(poller.SweepAsync, registry, configuration, logger, TimeProvider.System)
    {
    }

    /// <summary>The sweep and the clock as seams, for the tests. The sweep is handed the runs touched since the last one, or
    /// null for a full sweep.</summary>
    internal RunObservationService(
        Func<IReadOnlySet<Guid>?, CancellationToken, Task> sweep, MonitorRunRegistry registry,
        IConfiguration configuration, ILogger<RunObservationService> logger, TimeProvider time)
    {
        _sweep = sweep;
        _registry = registry;
        _logger = logger;
        _time = time;
        _window = TimeSpan.FromSeconds(
            configuration.GetValue("CritterStack:RunObservationWindowSeconds", RunSweepCadence.DefaultWindow.TotalSeconds));
        _backstop = TimeSpan.FromSeconds(
            configuration.GetValue("CritterStack:RunObservationBackstopSeconds", RunSweepCadence.DefaultBackstop.TotalSeconds));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Subscribe BEFORE the first sweep, or a batch landing between the two is only picked up
        // by the backstop.
        _registry.RunsChanged += onRunsChanged;

        try
        {
            // The first sweep reads the whole board: nothing is folded yet.
            var full = true;
            while (!stoppingToken.IsCancellationRequested)
            {
                // Taken before the sweep, so a change arriving DURING it still wakes the next
                // one — the same ordering rule CoordinationChangeSignal.Changed documents. The touched runs are taken
                // after the signal: a batch landing in between is in this sweep and pulses one more, never missed.
                var changed = _ingested.Changed;
                HashSet<Guid> touched;
                lock (_gate)
                {
                    touched = _touched;
                    _touched = [];
                    _settled = false;
                }

                try
                {
                    await _sweep(full ? null : touched, stoppingToken);
                    full = false;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    // The runs it was handed may not have landed: the next sweep reads the whole board.
                    full = true;
                    _logger.LogError(e, "Run observation sweep failed");
                }

                try
                {
                    // The backstop's sweep is a full reconciliation.
                    if (!await waitForDueAsync(changed, _time.GetUtcNow(), stoppingToken)) full = true;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            _registry.RunsChanged -= onRunsChanged;
        }
    }

    // Returns when the next sweep is due: true when some batch arrived (a run settled, or a window passed since), false for
    // the backstop.
    private async Task<bool> waitForDueAsync(Task changed, DateTimeOffset lastSweep, CancellationToken ct)
    {
        var ingested = false;
        var settled = false;

        while (true)
        {
            if (changed.IsCompleted)
            {
                ingested = true;

                // Re-armed BEFORE reading what arrived, for the same ordering rule as above.
                changed = _ingested.Changed;
                lock (_gate) settled = _settled;
            }

            var wait = RunSweepCadence.Due(lastSweep, ingested, settled, _window, _backstop) - _time.GetUtcNow();
            if (wait <= TimeSpan.Zero) return ingested;

            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var delay = Task.Delay(wait, _time, timer.Token);
            await Task.WhenAny(changed, delay);
            timer.Cancel();
            ct.ThrowIfCancellationRequested();
        }
    }

    // Must not throw: this runs on the ingestion path, after MonitorRunRegistry.Record or SweepOrphans.
    private void onRunsChanged(RunChanges change)
    {
        try
        {
            lock (_gate)
            {
                _touched.UnionWith(change.Runs);
                if (change.Finished.Count > 0 || change.Orphaned.Count > 0) _settled = true;
            }

            _ingested.Pulse();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to pulse the run-observation signal");
        }
    }
}
