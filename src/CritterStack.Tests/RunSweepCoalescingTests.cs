using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#21: the run sweep is coalesced while batches arrive, at once when a run settles, and still backstopped. Driven
/// by a manual clock: the service is only ever moved by recording a batch or advancing the clock while it is parked, so
/// nothing here depends on how long anything takes.
/// </summary>
public class RunSweepCoalescingTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(300);

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-coalesce-{Guid.NewGuid():N}");
    private readonly MonitorRunRegistry _registry;
    private readonly ManualClock _clock = new(T0);
    private readonly List<DateTimeOffset> _sweeps = [];
    private readonly List<IReadOnlySet<Guid>?> _touched = [];
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));
    private Func<IReadOnlySet<Guid>?, CancellationToken, Task>? _duringSweep;
    private RunObservationService? _service;

    public RunSweepCoalescingTests() => _registry = new MonitorRunRegistry(_dataPath);

    public void Dispose()
    {
        _service?.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        _service?.Dispose();
        _registry.Dispose();
        _timeout.Dispose();
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    [Fact]
    public void the_cadence_sweeps_at_once_for_a_settled_run_after_a_window_for_a_batch_and_else_at_the_backstop()
    {
        RunSweepCadence.Due(T0, ingested: false, settled: false, Window, Backstop).ShouldBe(T0 + Backstop);
        RunSweepCadence.Due(T0, ingested: true, settled: false, Window, Backstop).ShouldBe(T0 + Window);
        RunSweepCadence.Due(T0, ingested: true, settled: true, Window, Backstop).ShouldBe(DateTimeOffset.MinValue);
        RunSweepCadence.DefaultWindow.ShouldBe(TimeSpan.FromSeconds(3));
        RunSweepCadence.DefaultBackstop.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task a_burst_of_batches_is_swept_once_per_window()
    {
        await startAsync();
        var run = Guid.NewGuid();

        // 18 batches half a second apart, none finishing anything: 4.5 seconds of a busy gate.
        for (var i = 0; i < 18; i++)
        {
            await ingestAsync(i == 0 ? started(run) : [scenarioFinished(run, $"F/s{i}")]);
            await advanceAsync(TimeSpan.FromMilliseconds(500));
        }

        _sweeps.ShouldBe([T0, T0.AddSeconds(3), T0.AddSeconds(6), T0.AddSeconds(9)]);
    }

    [Fact]
    public async Task a_batch_after_a_quiet_window_is_swept_at_once()
    {
        await startAsync();
        await advanceAsync(TimeSpan.FromSeconds(10));

        await ingestAsync(started(Guid.NewGuid()), expectSweep: true);

        _sweeps.ShouldBe([T0, T0.AddSeconds(10)]);
    }

    [Fact]
    public async Task a_finished_run_is_swept_at_once_without_waiting_for_the_window()
    {
        await startAsync();
        var run = Guid.NewGuid();
        await ingestAsync(started(run));
        await ingestAsync([scenarioFinished(run, "F/s")]);
        _sweeps.ShouldBe([T0], "progress alone waits for the window");

        await ingestAsync([new RunFinished(run, 0, 1, 0, 0, 0, T0)], expectSweep: true);

        _sweeps.ShouldBe([T0, T0], "a gate's verdict is swept at once, the clock never moved");
    }

    [Fact]
    public async Task the_backstop_still_sweeps_with_nothing_ingested()
    {
        await startAsync();

        await advanceAsync(Backstop - TimeSpan.FromSeconds(1));
        _sweeps.ShouldBe([T0]);

        await advanceAsync(TimeSpan.FromSeconds(1));
        _sweeps.ShouldBe([T0, T0 + Backstop]);
    }

    [Fact]
    public async Task a_batch_landing_during_a_sweep_is_swept_after_the_next_window()
    {
        var run = Guid.NewGuid();
        await startAsync();
        await ingestAsync(started(run));

        // Ingestion goes on while the window's sweep runs: that batch must not wait for the backstop.
        _duringSweep = (_, _) => { _duringSweep = null; _registry.Record([scenarioFinished(run, "F/late")]); return Task.CompletedTask; };
        await advanceAsync(Window);
        _clock.NextDue.ShouldBe(T0 + Window + Window);

        await advanceAsync(Window);
        _sweeps.ShouldBe([T0, T0 + Window, T0 + Window + Window]);
    }

    [Fact]
    public async Task the_last_batch_of_a_burst_lands_its_facts()
    {
        var stores = ObservationStores.Empty();
        var poller = new BobcatPoller(new LocalRunsClient(_registry), new InMemoryObservationRecorder(stores),
            NullLogger<BobcatPoller>.Instance);
        _duringSweep = poller.SweepAsync;
        await startAsync();

        var run = Guid.NewGuid();
        await ingestAsync(started(run, "plan/node"));
        for (var i = 0; i < 5; i++)
        {
            await ingestAsync([scenarioFinished(run, $"Calc/s{i}")]);
            await advanceAsync(TimeSpan.FromSeconds(1));
        }

        // Calc/s3 and Calc/s4 arrived after the sweep at T0+3, and nothing more arrives to pulse.
        stores.Specs.VerdictFor("Calc/s2", "plan", "node").ShouldNotBeNull();
        stores.Specs.VerdictFor("Calc/s4", "plan", "node").ShouldBeNull();
        await advanceAsync(TimeSpan.FromSeconds(1));

        stores.Specs.VerdictFor("Calc/s3", "plan", "node")!.Outcome.ShouldBe("CleanPass");
        stores.Specs.VerdictFor("Calc/s4", "plan", "node")!.Outcome.ShouldBe("CleanPass");
        _sweeps.ShouldBe([T0, T0.AddSeconds(3), T0.AddSeconds(6)]);
    }

    [Fact]
    public async Task each_sweep_is_handed_the_runs_touched_since_the_last_and_the_first_reads_the_whole_board()
    {
        await startAsync();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());

        await ingestAsync(started(a));
        await ingestAsync(started(b));
        await ingestAsync([scenarioFinished(a, "F/one")]);
        await advanceAsync(Window);
        await ingestAsync([scenarioFinished(b, "F/two")]);
        await advanceAsync(Window);

        var touched = touchedPerSweep();
        touched.Count.ShouldBe(3);
        touched[0].ShouldBeNull("nothing is folded yet: the first sweep reads every run");
        touched[1].ShouldBe(new HashSet<Guid> { a, b }, ignoreOrder: true);
        touched[2].ShouldBe(new HashSet<Guid> { b }, "only what arrived after the last sweep");
    }

    [Fact]
    public async Task an_orphaned_run_is_swept_at_once_and_named()
    {
        var registry = new MonitorRunRegistry(_dataPath + "-orphans", orphanAfter: TimeSpan.FromSeconds(30), time: _clock);
        try
        {
            var run = Guid.NewGuid();
            await startAsync(registry);
            await ingestAsync(started(run), registry: registry);
            await advanceAsync(Window);

            // Silent past the orphan limit: the orphan sweep settles the run, and that is swept with the clock not moving.
            await advanceAsync(TimeSpan.FromSeconds(31));
            var (created, sweeps) = (_clock.Created, sweepCount());
            registry.SweepOrphans().Count.ShouldBe(1);
            await parkedAsync(created, sweeps, expectSweep: true);

            touchedPerSweep()[^1].ShouldBe(new HashSet<Guid> { run });
        }
        finally
        {
            _service?.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            _service?.Dispose();
            _service = null;
            registry.Dispose();
            try { Directory.Delete(_dataPath + "-orphans", recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task the_backstop_sweep_reads_the_whole_board()
    {
        await startAsync();
        await ingestAsync(started(Guid.NewGuid()));
        await advanceAsync(Window);

        await advanceAsync(Backstop);

        var touched = touchedPerSweep();
        touched.Count.ShouldBe(3);
        touched[1].ShouldNotBeNull("a window's sweep is incremental");
        touched[2].ShouldBeNull("the backstop is a full reconciliation");
    }

    [Fact]
    public async Task a_sweep_after_one_that_failed_reads_the_whole_board()
    {
        await startAsync();
        var run = Guid.NewGuid();
        _duringSweep = (_, _) => { _duringSweep = null; throw new InvalidOperationException("the store said no"); };
        await ingestAsync(started(run));
        await advanceAsync(Window);

        await ingestAsync([scenarioFinished(run, "F/s")]);
        await advanceAsync(Window);

        var touched = touchedPerSweep();
        touched.Count.ShouldBe(3);
        touched[1].ShouldNotBeNull();
        touched[2].ShouldBeNull("what the failed sweep was handed may never have landed");
    }

    // ── the harness ──────────────────────────────────────────────────────────────────────────

    private async Task startAsync(MonitorRunRegistry? registry = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CritterStack:RunObservationWindowSeconds"] = Window.TotalSeconds.ToString(),
            ["CritterStack:RunObservationBackstopSeconds"] = Backstop.TotalSeconds.ToString()
        }).Build();

        _service = new RunObservationService(sweepAsync, registry ?? _registry, config, NullLogger<RunObservationService>.Instance, _clock);
        await _service.StartAsync(_timeout.Token);
        await parkedAsync(createdBefore: 0, sweepsBefore: 0, expectSweep: true);
    }

    private async Task sweepAsync(IReadOnlySet<Guid>? touched, CancellationToken ct)
    {
        lock (_sweeps)
        {
            _sweeps.Add(_clock.GetUtcNow());
            _touched.Add(touched?.ToHashSet());
        }

        if (_duringSweep is { } during) await during(touched, ct);
    }

    private List<IReadOnlySet<Guid>?> touchedPerSweep()
    {
        lock (_sweeps) return _touched.ToList();
    }

    // Record a batch while the service is parked and wait until it has parked again.
    private async Task ingestAsync(MonitorEvent[] batch, bool expectSweep = false, MonitorRunRegistry? registry = null)
    {
        var (created, sweeps) = (_clock.Created, sweepCount());
        (registry ?? _registry).Record(batch);
        await parkedAsync(created, sweeps, expectSweep);
    }

    // Move the clock while the service is parked and wait until it has parked again.
    private async Task advanceAsync(TimeSpan by)
    {
        var (created, sweeps) = (_clock.Created, sweepCount());
        var fired = _clock.Advance(by);
        if (fired > 0) await parkedAsync(created, sweeps, expectSweep: true);
    }

    // Parked: it made a new timer since, holds exactly one, and swept once more when a sweep was due. A wake that only
    // recomputes the due time makes a timer too, so "made a new one" is what tells a processed pulse from a pending one.
    private async Task parkedAsync(int createdBefore, int sweepsBefore, bool expectSweep)
    {
        var expected = sweepsBefore + (expectSweep ? 1 : 0);
        while (!(_clock.Created > createdBefore && _clock.Pending == 1 && sweepCount() == expected))
        {
            sweepCount().ShouldBeLessThanOrEqualTo(expected, $"swept at {string.Join(", ", sweepTimes())}");
            _timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
            await Task.Delay(1, _timeout.Token);
        }
    }

    private List<DateTimeOffset> sweepTimes()
    {
        lock (_sweeps) return _sweeps.ToList();
    }

    private int sweepCount()
    {
        lock (_sweeps) return _sweeps.Count;
    }

    private static MonitorEvent[] started(Guid run, string tag = "plan/node")
        => [new RunStarted(run, "Demo", "/repo", "main", "in-process", T0, 20) { Tag = tag }];

    private static MonitorEvent scenarioFinished(Guid run, string uid)
        => new ScenarioFinished(run, uid, "CleanPass", 1, 5, null, At: T0);

    /// <summary>A clock that moves only when told, with one-shot timers (all <c>Task.Delay</c> asks for).</summary>
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private readonly Lock _gate = new();
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = start;
        private int _created;

        public int Created { get { lock (_gate) return _created; } }
        public int Pending { get { lock (_gate) return _timers.Count; } }
        public DateTimeOffset? NextDue { get { lock (_gate) return _timers.Count == 0 ? null : _timers.Min(x => x.Due); } }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate) return _now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback, state);
            lock (_gate) _created++;
            timer.Change(dueTime, period);
            return timer;
        }

        public int Advance(TimeSpan by)
        {
            List<Timer> due;
            lock (_gate)
            {
                _now += by;
                due = _timers.Where(x => x.Due <= _now).ToList();
                foreach (var timer in due) _timers.Remove(timer);
            }

            foreach (var timer in due) timer.Fire();
            return due.Count;
        }

        private sealed class Timer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._gate)
                {
                    clock._timers.Remove(this);
                    if (dueTime == Timeout.InfiniteTimeSpan) return true;
                    Due = clock._now + dueTime;
                    clock._timers.Add(this);
                }

                return true;
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (clock._gate) clock._timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
