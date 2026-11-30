using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination;
using Stoat.Coordination.Observations;

namespace Stoat.Tests;

/// <summary>
/// Run observation after the poller was retired (2026-09-18): the registry is read in-process,
/// and a sweep is driven by ingestion rather than by a clock.
/// </summary>
public class RunObservationTests : IDisposable
{
    private readonly string _dataPath =
        Path.Combine(Path.GetTempPath(), $"stoat-runobs-{Guid.NewGuid():N}");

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

        var runs = await new LocalRunsClient(reg, new RunRows()).FetchAsync(CancellationToken.None);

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

        var scenarios = await new LocalRunsClient(reg, new RunRows()).FetchScenariosAsync(id, CancellationToken.None);

        scenarios.Select(s => s.Uid).OrderBy(x => x)
            .ShouldBe(["Calc/adds", "Calc/fails"]);
        scenarios.Single(s => s.Uid == "Calc/fails").Outcome.ShouldBe("Failed");
    }

    [Fact]
    public async Task an_unknown_run_is_empty_evidence_and_never_null()
    {
        using var reg = registry();

        var scenarios = await new LocalRunsClient(reg, new RunRows())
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
        var poller = new BobcatPoller(new LocalRunsClient(reg, new RunRows()), recorder,
            NullLogger<BobcatPoller>.Instance);

        // A backstop far longer than this test can wait: anything observed below got there
        // because ingestion pulsed, not because a timer elapsed.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stoat:RunObservationBackstopSeconds"] = "600"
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
