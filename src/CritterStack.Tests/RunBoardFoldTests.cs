using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.NuGet;
using CritterStack.Coordination.Observations;
using CritterStack.Coordination.Sessions;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#21, fix 2: a sweep reads and re-folds only the runs the batches since the last one touched
/// (<c>MonitorRunRegistry.RunsChanged</c>, bobcat#887), and what it records is exactly what a full rebuild over the same
/// board records. The registry runs on a fake clock, so the orphan sweep is driven, never waited for.
/// </summary>
public class RunBoardFoldTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Method = "Discounts/Discount is applied";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-fold-{Guid.NewGuid():N}");
    private readonly FakeTimeProvider _clock = new(T0);
    private readonly MonitorRunRegistry _registry;
    private readonly LocalRunsClient _local;
    private readonly CapturingRecorder _recorder = new();
    private readonly HashSet<Guid> _touched = [];
    private bool _listening = true;

    public RunBoardFoldTests()
    {
        _registry = new MonitorRunRegistry(_dataPath, retainedRuns: 2, orphanAfter: TimeSpan.FromSeconds(30), time: _clock);
        _registry.RunsChanged += change =>
        {
            if (_listening) _touched.UnionWith(change.Runs);
        };
        _local = new LocalRunsClient(_registry);
    }

    public void Dispose()
    {
        _registry.Dispose();
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    [Fact]
    public async Task an_incremental_sweep_reads_only_the_runs_its_batches_touched()
    {
        var poller = pollerOver(_local);
        for (var i = 0; i < 10; i++)
        {
            var run = Guid.NewGuid();
            _registry.Record([started(run, $"Suite{i}", "plan/node"), .. spec(run, "Cart/adds", "CleanPass", T0.AddSeconds(i)), finished(run)]);
        }

        await poller.SweepAsync(_touched.ToHashSet(), CancellationToken.None);
        poller.RunsRead.ShouldBe(10, "the first sweep reads the whole board: nothing was folded yet");
        _touched.Clear();

        var busy = Guid.NewGuid();
        _registry.Record([started(busy, "Busy", "plan/node")]);
        await sweepAsync(poller);
        poller.RunsRead.ShouldBe(11, "a run the board gained is read, and nothing else");

        _registry.Record(spec(busy, "Cart/removes", "Failed", T0.AddMinutes(1)));
        _registry.Record(spec(busy, "Cart/adds", "CleanPass", T0.AddMinutes(1)));
        await sweepAsync(poller);
        poller.RunsRead.ShouldBe(12, "two batches on one run since the last sweep: that run, once");

        await sweepAsync(poller);
        poller.RunsRead.ShouldBe(12, "nothing touched, nothing read");

        await shouldEqualAFullRebuildAsync();
        _recorder.Evidence!.Verdicts.Single(x => x.Identity == "Cart/adds").RunId.ShouldBe(busy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task a_sequence_of_incremental_sweeps_folds_to_exactly_what_a_full_rebuild_does(bool composedConsole)
    {
        // The wire-shaped client reads through IBobcatRunsClient's own defaults, as a remote console's would.
        IBobcatRunsClient client = composedConsole ? _local : new WireShapedClient(_local);
        var poller = pollerOver(client);
        await poller.SweepAsync(CancellationToken.None);

        var random = new Random(21);
        var live = new List<(Guid Run, string Suite)>();
        var (sweeps, read, onBoard, rows, forwarded, removedByHand) = (0, 0L, 0, 0, 0, 0);

        for (var step = 0; step < 400; step++)
        {
            switch (random.Next(10))
            {
                case 0 or 1 when live.Count < 6:
                {
                    var run = Guid.NewGuid();
                    var suite = random.Next(2) == 0 ? "Shop" : "Billing";
                    _registry.Record([started(run, suite, pick(random, Tags), T0.AddSeconds(random.Next(3)))]);
                    live.Add((run, suite));
                    break;
                }
                case 2 when live.Count > 0:
                {
                    // Finishing a run past its suite's cap of two ejects the oldest: RunChanges.Removed.
                    var (run, _) = live[random.Next(live.Count)];
                    live.RemoveAll(x => x.Run == run);
                    _registry.Record([finished(run)]);
                    break;
                }
                case 3 when random.Next(4) == 0:
                {
                    // By hand, which raises no event: the next sweep still has to drop it.
                    var finished = _registry.ReadAll(all => all.Where(x => x.Finished).Select(x => x.RunId).ToList());
                    if (finished.Count > 0 && _registry.Remove(finished[random.Next(finished.Count)])) removedByHand++;
                    break;
                }
                case 4 when random.Next(6) == 0:
                    // Silence past the limit: the orphan sweep settles every live run, and a later batch un-orphans one.
                    _clock.Advance(TimeSpan.FromSeconds(31));
                    _registry.SweepOrphans();
                    break;
                case 5 when live.Count > 0 && random.Next(3) == 0:
                {
                    var (run, _) = live[random.Next(live.Count)];
                    _registry.Record(forwardedTest(run, pick(random, ["Shop.Tests.CartTests.adds", "9f00aa11"]), at(random)));
                    forwarded++;
                    break;
                }
                default:
                    if (live.Count == 0) break;
                    var (target, _) = live[random.Next(live.Count)];
                    var uid = pick(random, Uids);
                    // Three moments for every finish, so verdicts for one identity and tag tie across runs all the time.
                    _registry.Record(spec(target, uid, pick(random, Outcomes), at(random), uid.StartsWith(Method + " (") ? Method : null));
                    break;
            }

            // Sweep after some steps only, so a sweep folds what several batches touched, as the window coalesces them.
            if (random.Next(3) != 0) continue;

            var before = poller.RunsRead;
            await sweepAsync(poller);
            sweeps++;
            read += poller.RunsRead - before;
            onBoard += _registry.ReadAll(all => all.Count);

            await shouldEqualAFullRebuildAsync($"after step {step}");
            rows += _recorder.Evidence!.Verdicts.Count(x => x.Parent is not null);
        }

        // Not vacuous: it swept often, read far less than the board each time, and folded rows, retries and removals.
        sweeps.ShouldBeGreaterThan(100);
        read.ShouldBeLessThan(onBoard / 2, "incremental sweeps read only what changed");
        rows.ShouldBeGreaterThan(0);
        forwarded.ShouldBeGreaterThan(0);
        removedByHand.ShouldBeGreaterThan(0);
        _recorder.Evidence!.Verdicts.ShouldNotContain(x => !SpecVerdict.IsSpecIdentity(x.Identity), "a forwarded test is never evidence");
    }

    [Fact]
    public async Task a_run_taken_off_the_board_takes_its_verdicts_with_it()
    {
        var poller = pollerOver(_local);
        var (older, newer) = (Guid.NewGuid(), Guid.NewGuid());
        _registry.Record([
            started(older, "Shop", "plan/node"),
            .. spec(older, "Cart/adds", "CleanPass", T0.AddSeconds(1)),
            .. spec(older, $"{Method} (Gold)", "CleanPass", T0.AddSeconds(1), Method),
            finished(older)
        ]);
        _registry.Record([
            started(newer, "Billing", "plan/node"),
            .. spec(newer, "Cart/adds", "Failed", T0.AddSeconds(2)),
            .. spec(newer, $"{Method} (Silver)", "Failed", T0.AddSeconds(2), Method),
            finished(newer)
        ]);
        await poller.SweepAsync(CancellationToken.None);
        verdictFor("Cart/adds")!.Outcome.ShouldBe("Failed");
        verdictFor(Method)!.Outcome.ShouldBe("Failed");

        // Ejected by hand: no event, nothing touched, and still the newer run's verdicts go with it.
        _touched.Clear();
        _registry.Remove(newer).ShouldBeTrue();
        var read = poller.RunsRead;
        await sweepAsync(poller);

        poller.RunsRead.ShouldBe(read, "dropping a run reads nothing");
        _recorder.Runs!.Runs.Select(x => x.RunId).ShouldBe([older]);
        verdictFor("Cart/adds")!.Outcome.ShouldBe("CleanPass", "the run still on the board speaks again");
        verdictFor(Method)!.Outcome.ShouldBe("CleanPass", "the theory row the removed run held is gone from the method's fold");
        _recorder.Evidence!.Verdicts.ShouldNotContain(x => x.RunId == newer);
        await shouldEqualAFullRebuildAsync();

        // Ejected for the suite's cap when a third Shop run finishes: RunChanges.Removed.
        var (second, third) = (Guid.NewGuid(), Guid.NewGuid());
        _registry.Record([started(second, "Shop", "plan/node", T0.AddMinutes(1)), .. spec(second, "Orders/refund", "CleanPass", T0.AddMinutes(1)), finished(second)]);
        _registry.Record([started(third, "Shop", "plan/node", T0.AddMinutes(2)), .. spec(third, "Orders/refund", "Failed", T0.AddMinutes(2)), finished(third)]);
        await sweepAsync(poller);

        _recorder.Runs!.Runs.Select(x => x.RunId).ShouldBe([second, third], ignoreOrder: true);
        _recorder.Evidence!.Verdicts.ShouldNotContain(x => x.RunId == older, "the capped run's verdicts went with it");
        verdictFor("Cart/adds").ShouldBeNull();
        await shouldEqualAFullRebuildAsync();
    }

    [Fact]
    public async Task the_backstops_full_sweep_reconciles_what_the_events_never_said()
    {
        var poller = pollerOver(_local);
        var run = Guid.NewGuid();
        _registry.Record([started(run, "Shop", "plan/node"), .. spec(run, "Cart/adds", "CleanPass", T0.AddSeconds(1))]);
        await sweepAsync(poller);

        // A batch the sweep never hears about: the incremental fold cannot see it, and drifts.
        _listening = false;
        _registry.Record(spec(run, "Cart/adds", "Failed", T0.AddSeconds(5)));
        _listening = true;
        await sweepAsync(poller);
        verdictFor("Cart/adds")!.Outcome.ShouldBe("CleanPass");

        var read = poller.RunsRead;
        await poller.SweepAsync(null, CancellationToken.None);

        poller.RunsRead.ShouldBe(read + 1, "the backstop reads every run on the board");
        verdictFor("Cart/adds")!.Outcome.ShouldBe("Failed");
        await shouldEqualAFullRebuildAsync();
    }

    [Fact]
    public async Task a_sweep_that_could_not_read_the_board_makes_the_next_one_read_all_of_it()
    {
        var flaky = new FlakyClient(_local);
        var poller = pollerOver(flaky);
        var run = Guid.NewGuid();
        _registry.Record([started(run, "Shop", "plan/node"), .. spec(run, "Cart/adds", "CleanPass", T0.AddSeconds(1))]);
        await sweepAsync(poller);

        flaky.Fail = true;
        _registry.Record(spec(run, "Cart/removes", "CleanPass", T0.AddSeconds(2)));
        await sweepAsync(poller);
        _recorder.Evidence!.Error.ShouldNotBeNull();

        flaky.Fail = false;
        var read = poller.RunsRead;
        await sweepAsync(poller);

        poller.RunsRead.ShouldBe(read + 1);
        flaky.FullReads.ShouldBe(2, "the first sweep, and the one after the failure");
        await shouldEqualAFullRebuildAsync();
    }

    // ── the harness ──────────────────────────────────────────────────────────────────────────

    private static readonly string?[] Tags = [null, "plan/a", "plan/b", "plan/a/core/Shop.Tests.net10.0"];
    private static readonly string[] Uids = ["Cart/adds", "Cart/removes", "Orders/a refund", $"{Method} (Gold)", $"{Method} (Silver)"];
    private static readonly string[] Outcomes = ["CleanPass", "Failed", "PassOnRetry", "AcceptanceFailing"];

    private static T pick<T>(Random random, T[] from) => from[random.Next(from.Length)];

    private static DateTimeOffset at(Random random) => T0.AddSeconds(random.Next(3));

    private BobcatPoller pollerOver(IBobcatRunsClient client) => new(client, _recorder, NullLogger<BobcatPoller>.Instance);

    private async Task sweepAsync(BobcatPoller poller)
    {
        var touched = _touched.ToHashSet();
        _touched.Clear();
        await poller.SweepAsync(touched, CancellationToken.None);
    }

    // What a full sweep over the board as it stands now would record, field for field and in order.
    private async Task shouldEqualAFullRebuildAsync(string? when = null)
    {
        var board = await _local.FetchBoardAsync(CancellationToken.None);

        _recorder.Runs!.Error.ShouldBeNull();
        _recorder.Runs.Runs.ShouldBe(board.Select(x => x.Run).ToList(), when);
        _recorder.Evidence!.Verdicts.ShouldBe(BobcatPoller.Evidence(board).Verdicts, when);
    }

    private SpecVerdict? verdictFor(string identity)
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(_recorder.Evidence!);
        return cache.VerdictFor(identity, "plan", "node");
    }

    private static MonitorEvent started(Guid run, string suite, string? tag, DateTimeOffset? at = null)
        => new RunStarted(run, suite, "/repo", "main", "supervised", at ?? T0, 10) { Tag = tag };

    private static MonitorEvent[] spec(Guid run, string uid, string outcome, DateTimeOffset at, string? parent = null)
    {
        var slash = uid.IndexOf('/');
        return
        [
            new ScenarioStarted(run, uid, uid[..slash], uid[(slash + 1)..], 1, at, ParentSpecId: parent),
            new ScenarioFinished(run, uid, outcome, 1, 5, null, At: at, ParentSpecId: parent)
        ];
    }

    private static MonitorEvent[] forwardedTest(Guid run, string uid, DateTimeOffset at)
        => [new TestStarted(run, uid, uid, 1, at), new TestFinished(run, uid, uid, "Passed", 3, 1, at)];

    private static MonitorEvent finished(Guid run) => new RunFinished(run, 0, 1, 0, 0, 0, T0.AddMinutes(5));

    /// <summary>Only the wire's two reads, so the board and delta reads are <see cref="IBobcatRunsClient"/>'s defaults.</summary>
    private sealed class WireShapedClient(LocalRunsClient inner) : IBobcatRunsClient
    {
        public Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct) => inner.FetchAsync(ct);

        public Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
            => inner.FetchScenariosAsync(runId, ct);
    }

    private sealed class FlakyClient(LocalRunsClient inner) : IBobcatRunsClient
    {
        public bool Fail { get; set; }
        public int FullReads { get; private set; }

        public Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct) => inner.FetchAsync(ct);

        public Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
            => inner.FetchScenariosAsync(runId, ct);

        public Task<IReadOnlyList<BobcatBoardRun>> FetchBoardAsync(CancellationToken ct)
        {
            if (Fail) throw new HttpRequestException("the console is not answering");
            FullReads++;
            return inner.FetchBoardAsync(ct);
        }

        public Task<BobcatBoardDelta> FetchBoardDeltaAsync(Func<Guid, bool> read, CancellationToken ct)
            => Fail ? throw new HttpRequestException("the console is not answering") : inner.FetchBoardDeltaAsync(read, ct);
    }

    /// <summary>Keeps the last runs and evidence a sweep recorded.</summary>
    private sealed class CapturingRecorder : IObservationRecorder
    {
        public BobcatObservation? Runs { get; private set; }
        public SpecEvidenceObservation? Evidence { get; private set; }

        public Task<bool> RecordAsync(BobcatObservation observation, CancellationToken ct)
        {
            Runs = observation;
            return Task.FromResult(true);
        }

        public Task<bool> RecordAsync(SpecEvidenceObservation observation, CancellationToken ct)
        {
            Evidence = observation;
            return Task.FromResult(true);
        }

        public Task<bool> RecordAsync(GitHubObservation observation, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RecordAsync(PackagePin pin, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RecordAsync(NuGetObservation observation, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> RecordAsync(AgentSessionObservation observation, CancellationToken ct) => throw new NotSupportedException();
        public Task CaptureBaselineAsync(string plan, string nodeId, string baselineVersion, CancellationToken ct) => throw new NotSupportedException();
    }
}
