using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using CritterStack.Coordination.Runs;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination;
using CritterStack.Coordination.Observations;

namespace CritterStack.Tests;

/// <summary>
/// Run observation after the poller was retired (2026-09-18): the registry is read in-process,
/// and a sweep is driven by ingestion rather than by a clock.
/// </summary>
public class RunObservationTests : IDisposable
{
    private readonly string _dataPath =
        Path.Combine(Path.GetTempPath(), $"critterstack-runobs-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private MonitorRunRegistry registry() => new(_dataPath);

    private static MonitorEvent[] run(Guid id, string tag, params (string Uid, string? Outcome)[] scenarios)
    {
        var events = new List<MonitorEvent>
        {
            new RunStarted(id, "Demo", "/repo", "main", "in-process", DateTimeOffset.UtcNow, scenarios.Length)
            {
                Tag = tag
            }
        };

        foreach (var (uid, outcome) in scenarios)
        {
            if (outcome is null) events.Add(new ScenarioStarted(id, uid, "F", "S", 1, DateTimeOffset.UtcNow));
            else events.Add(new ScenarioFinished(id, uid, outcome, 1, 20, null));
        }

        return events.ToArray();
    }

    [Fact]
    public async Task reads_runs_straight_out_of_the_registry()
    {
        using var reg = registry();
        var id = Guid.NewGuid();
        reg.Record(run(id, "plan/node", ("Calc/adds", "CleanPass"), ("Calc/subtracts", null)));

        var runs = await new LocalRunsClient(reg).FetchAsync(CancellationToken.None);

        var observed = runs.ShouldHaveSingleItem();
        observed.RunId.ShouldBe(id);
        observed.Suite.ShouldBe("Demo");
        observed.Tag.ShouldBe("plan/node");
        // Only scenarios carrying an OUTCOME count as finished — a started-but-running scenario
        // is progress, not evidence.
        observed.ScenariosFinished.ShouldBe(1);
        observed.TotalScenarios.ShouldBe(2);
    }

    [Fact]
    public async Task scenarios_come_back_with_their_identities_and_verdicts()
    {
        using var reg = registry();
        var id = Guid.NewGuid();
        reg.Record(run(id, "plan/node", ("Calc/adds", "CleanPass"), ("Calc/fails", "Failed")));

        var scenarios = await new LocalRunsClient(reg).FetchScenariosAsync(id, CancellationToken.None);

        scenarios.Select(s => s.Uid).OrderBy(x => x)
            .ShouldBe(["Calc/adds", "Calc/fails"]);
        scenarios.Single(s => s.Uid == "Calc/fails").Outcome.ShouldBe("Failed");
    }

    [Fact]
    public async Task an_unknown_run_is_empty_evidence_and_never_null()
    {
        using var reg = registry();

        var scenarios = await new LocalRunsClient(reg)
            .FetchScenariosAsync(Guid.NewGuid(), CancellationToken.None);

        // Null here would fold to "this spec has no verdict" via a NullReferenceException in the
        // sweep, which is a crashed sweep rather than an un-proven slice.
        scenarios.ShouldBeEmpty();
    }

    [Fact]
    public void ingestion_announces_that_something_changed()
    {
        using var reg = registry();
        var pulses = 0;
        reg.Changed += () => pulses++;

        reg.Record(run(Guid.NewGuid(), "t", ("A/b", "CleanPass")));

        pulses.ShouldBe(1);
    }

    [Fact]
    public async Task a_sweep_follows_ingestion_rather_than_the_clock()
    {
        using var reg = registry();
        var stores = ObservationStores.Empty();
        var recorder = new InMemoryObservationRecorder(stores);
        var poller = new BobcatPoller(new LocalRunsClient(reg), recorder,
            NullLogger<BobcatPoller>.Instance);

        // A backstop far longer than this test can wait: anything observed below got there
        // because ingestion pulsed, not because a timer elapsed.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CritterStack:RunObservationBackstopSeconds"] = "600"
        }).Build();

        using var service = new RunObservationService(
            poller, reg, config, NullLogger<RunObservationService>.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await service.StartAsync(cts.Token);

        // ⚠️ Wait for the STARTUP sweep to land before recording anything. Without this the test
        // is vacuous: StartAsync returns before ExecuteAsync's first sweep, so a run recorded
        // immediately gets picked up by that sweep and the test passes with the subscription
        // deleted. Verified by falsification — it did.
        (await waitFor(() => stores.Runs.Observed, cts.Token)).ShouldBeTrue(
            "the startup sweep never completed");

        // From here, only a pulse can move the observation.
        var id = Guid.NewGuid();
        reg.Record(run(id, "plan/node", ("Calc/adds", "CleanPass")));

        var seen = await waitFor(() => stores.Runs.LatestFor("plan/node")?.RunId == id, cts.Token);
        await service.StopAsync(CancellationToken.None);

        seen.ShouldBeTrue("ingestion did not drive a sweep");
    }

    [Fact]
    public async Task one_read_of_the_board_folds_to_the_verdicts_the_run_by_run_reads_did()
    {
        // critterstack#21 moved the fold out of the registry's lock: one ReadAll copies the runs and their finished
        // scenarios, and the verdicts are computed from the copy. The run-by-run reads (the summary list, then each
        // run's detail) are the interface's default and the remote console's path, so they are the reference.
        using var reg = registry();
        var noon = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var (first, second, untagged, live) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        const string parent = "Discounts/Discount is applied";

        reg.Record(
        [
            new RunStarted(first, "Shop.Specs", "/repo", "main", "in-process", noon, 4) { Tag = "plan/a" },
            new ScenarioFinished(first, "Cart/adds", "Failed", 1, 5, "boom", At: noon.AddSeconds(1)),
            new ScenarioFinished(first, $"{parent} (Gold)", "CleanPass", 1, 5, null, At: noon.AddSeconds(2), ParentSpecId: parent),
            new ScenarioFinished(first, "Cart/coupon", "AcceptanceFailing", 1, 5, "not yet", At: noon.AddSeconds(3)),
            new RunFinished(first, 1, 1, 1, 0, 0, noon.AddMinutes(1))
        ]);
        reg.Record(
        [
            new RunStarted(second, "Shop.Specs", "/repo", "main", "in-process", noon.AddMinutes(2), 3) { Tag = "plan/a" },
            new ScenarioFinished(second, "Cart/adds", "PassOnRetry", 2, 5, null, At: noon.AddMinutes(3)),
            new ScenarioFinished(second, $"{parent} (Silver)", "Failed", 1, 5, "0", At: noon.AddMinutes(3), ParentSpecId: parent),
            new RunFinished(second, 1, 1, 1, 1, 0, noon.AddMinutes(4))
        ]);
        reg.Record(
        [
            new RunStarted(untagged, "Shop.Specs", "/repo", "main", "in-process", noon, 1),
            new ScenarioFinished(untagged, "Cart/adds", "CleanPass", 1, 5, null, At: noon.AddMinutes(9)),
            new RunFinished(untagged, 0, 1, 0, 0, 0, noon.AddMinutes(10))
        ]);
        reg.Record(run(live, "plan/b", ("Cart/adds", "Aborted"), ("Cart/running", null), ("Cart/coupon", null)));

        var local = new LocalRunsClient(reg);
        var oneRead = await local.FetchBoardAsync(CancellationToken.None);
        var runByRun = await ((IBobcatRunsClient)new runByRunClient(local)).FetchBoardAsync(CancellationToken.None);

        oneRead.Select(x => x.Run).ShouldBe(runByRun.Select(x => x.Run));
        oneRead.Select(x => x.Run).ShouldBe(await local.FetchAsync(CancellationToken.None));
        oneRead.Select(x => x.Scenarios).ShouldBe(runByRun.Select(x => x.Scenarios));
        oneRead.Single(x => x.Run.RunId == live).Scenarios.ShouldHaveSingleItem().Uid.ShouldBe("Cart/adds");

        var verdicts = BobcatPoller.Evidence(oneRead).Verdicts;
        verdicts.ShouldBe(BobcatPoller.Evidence(runByRun).Verdicts);
        verdicts.Select(x => (x.Identity, x.Tag, x.Outcome)).ShouldBe(
        [
            ("Cart/adds", null, "CleanPass"),
            ("Cart/adds", "plan/a", "PassOnRetry"),
            ("Cart/adds", "plan/b", "Aborted"),
            ("Cart/coupon", "plan/a", "AcceptanceFailing"),
            ($"{parent} (Gold)", "plan/a", "CleanPass"),
            ($"{parent} (Silver)", "plan/a", "Failed")
        ]);
    }

    // Only the two run-by-run reads, so FetchBoardAsync is the interface's default: the reference fold.
    private sealed class runByRunClient(IBobcatRunsClient inner) : IBobcatRunsClient
    {
        public Task<IReadOnlyList<BobcatRun>> FetchAsync(CancellationToken ct) => inner.FetchAsync(ct);

        public Task<IReadOnlyList<BobcatScenario>> FetchScenariosAsync(Guid runId, CancellationToken ct)
            => inner.FetchScenariosAsync(runId, ct);
    }

    private static async Task<bool> waitFor(Func<bool> condition, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (condition()) return true;
            try { await Task.Delay(25, ct); } catch (OperationCanceledException) { break; }
        }

        return false;
    }
}
