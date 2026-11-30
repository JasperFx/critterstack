using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Runs;

namespace Stoat.Tests;

/// <summary>
/// Bobcat's Acceptance lifecycle (bobcat#545). A failing Acceptance spec arrives as
/// <c>AcceptanceFailing</c>, never <c>Failed</c>; the run exits 0 because of it, not despite it. Each
/// test is named for the wrong answer it refuses.
/// </summary>
public class AcceptanceVerdictTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"stoat-acceptance-{Guid.NewGuid():N}");
    private readonly MonitorRunRegistry _registry;
    private readonly RunRows _rows = new();

    // What the console's ingest feeds both: the registry, and the facts its projection drops (RunRows).
    private void recordEvents(IReadOnlyList<MonitorEvent> events)
    {
        _registry.Record(events);
        _rows.Observe(events);
    }
    private static readonly Guid runId = Guid.NewGuid();

    public AcceptanceVerdictTests()
    {
        _registry = new MonitorRunRegistry(_dataPath);
        record(runId, "epic/suite-green");
    }

    private void record(Guid id, string? tag) => recordEvents(
    [
        new RunStarted(id, "Shop.Specs", "/repo", "main", "in-process", Noon, 3, Tag: tag),
        new ScenarioStarted(id, "Cart/Adding an item", "Cart", "Adding an item", 1, Noon),
        new ScenarioFinished(id, "Cart/Adding an item", "CleanPass", 1, 5, null, At: Noon.AddSeconds(1)),
        new ScenarioStarted(id, "Cart/Applying a coupon", "Cart", "Applying a coupon", 1, Noon),
        new ScenarioFinished(id, "Cart/Applying a coupon", "AcceptanceFailing", 1, 5, "coupon not applied",
            At: Noon.AddSeconds(2), Lifecycle: "Acceptance"),
        new ScenarioStarted(id, "Cart/Gift wrap", "Cart", "Gift wrap", 1, Noon),
        new ScenarioFinished(id, "Cart/Gift wrap", "AcceptanceFailing", 1, 5, "no gift wrap yet",
            At: Noon.AddSeconds(3), Lifecycle: "Acceptance"),
        new RunFinished(id, 0, 1, 0, 0, 0, Noon.AddMinutes(1), AcceptanceFailing: 2)
    ]);

    public void Dispose()
    {
        _registry.Dispose();
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    private const string GatePlan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
          - id: coupons
            kind: slice
            pattern: command
            specs: [Cart/Adding an item, Cart/Applying a coupon]
        """;

    private async Task<PlanStatusView> statusFromTheRegistry()
    {
        var stores = ObservationStores.Empty();
        var poller = new BobcatPoller(new LocalRunsClient(_registry, _rows), new InMemoryObservationRecorder(stores),
            NullLogger<BobcatPoller>.Instance);
        await poller.SweepAsync(CancellationToken.None);

        var result = PlanParser.Parse(GatePlan);
        result.Errors.ShouldBeEmpty();
        return PlanStatus.For(new RegisteredPlan("epic", PlanSource.Store, result.Document, null, Noon, []), stores);
    }

    [Fact]
    public async Task a_run_whose_only_non_passing_specs_are_acceptance_failing_is_a_green_gate_not_a_failed_one()
    {
        var gate = (await statusFromTheRegistry()).Nodes.Single(x => x.Id == "suite-green");

        gate.Status.ShouldBe("done");
        gate.Detail.ShouldBe("Shop.Specs passed (1 clean; acceptance: failing 2)");
    }

    [Fact]
    public void a_gate_on_a_run_from_an_older_publisher_says_nothing_about_acceptance()
    {
        var run = new BobcatRun(Guid.NewGuid(), "Shop.Specs", true, false, 0, Noon, "epic/suite-green", 3, 3, 3, 0, 0, 0);
        var runs = new BobcatStatusCache();
        runs.Upsert(new BobcatObservation([run], null, Noon));
        var result = PlanParser.Parse(GatePlan);

        var gate = PlanStatus.For(new RegisteredPlan("epic", PlanSource.Store, result.Document, null, Noon, []),
                ObservationStores.Empty() with { Runs = runs })
            .Nodes.Single(x => x.Id == "suite-green");

        gate.Detail.ShouldBe("Shop.Specs passed (3 clean)");
    }

    [Fact]
    public async Task an_acceptance_spec_not_yet_passing_leaves_its_slice_waiting_never_failed_and_never_done()
    {
        // An untagged run (a person, or CI): the gate's tagged run is not this slice's evidence.
        record(Guid.NewGuid(), tag: null);

        var slice = (await statusFromTheRegistry()).Nodes.Single(x => x.Id == "coupons");

        slice.Status.ShouldBe("waiting");
        slice.Detail.ShouldBe("1 of 2 specs acceptance: failing (not yet passing): Cart/Applying a coupon");
    }

    [Fact]
    public void list_runs_counts_acceptance_failing_apart_from_failed()
    {
        // Bobcat.Ui's own /api/runs summary no longer carries the count (its projection keeps no AcceptanceFailing);
        // critterstack's list_runs does, from RunRows.
        var summary = JsonDocument.Parse(MonitorTools.ListRuns(_registry, _rows)).RootElement.EnumerateArray().Single();

        summary.GetProperty("exitCode").GetInt32().ShouldBe(0);
        summary.GetProperty("counts").GetProperty("failed").GetInt32().ShouldBe(0);
        summary.GetProperty("acceptanceFailing").GetInt32().ShouldBe(2);
    }

    [Fact]
    public void a_supervised_run_that_reports_no_count_still_counts_the_acceptance_failing_scenarios_it_saw()
    {
        var supervised = Guid.NewGuid();
        recordEvents(
        [
            new RunStarted(supervised, "Shop.Specs", "/repo", null, "supervised", Noon.AddHours(1), 1),
            new ScenarioFinished(supervised, "Cart/Gift wrap", "AcceptanceFailing", 1, 5, "no gift wrap yet"),
            new RunFinished(supervised, 0, 0, 0, 0, 0, Noon.AddHours(1).AddMinutes(1))
        ]);

        JsonDocument.Parse(MonitorTools.ListRuns(_registry, _rows)).RootElement.EnumerateArray()
            .Single(x => x.GetProperty("runId").GetGuid() == supervised)
            .GetProperty("acceptanceFailing").GetInt32().ShouldBe(1);
    }

    [Fact]
    public void the_mcp_tools_never_list_an_acceptance_spec_as_failing_and_name_it_apart()
    {
        var failing = parse(MonitorTools.FailingTests(_registry, _rows, runId.ToString()));
        failing.GetProperty("failing").GetArrayLength().ShouldBe(0);
        failing.GetProperty("acceptanceFailing").EnumerateArray()
            .Select(x => x.GetProperty("uid").GetString())
            .ShouldBe(["Cart/Applying a coupon", "Cart/Gift wrap"]);

        var status = parse(MonitorTools.RunStatus(_registry, _rows, runId.ToString()));
        var counts = status.GetProperty("run").GetProperty("counts");
        counts.GetProperty("failed").GetInt32().ShouldBe(0);
        counts.GetProperty("acceptanceFailing").GetInt32().ShouldBe(2);
        status.GetProperty("run").GetProperty("acceptanceFailing").GetInt32().ShouldBe(2);
        status.GetProperty("scenarios").EnumerateArray()
            .Single(x => x.GetProperty("uid").GetString() == "Cart/Gift wrap")
            .GetProperty("lifecycle").GetString().ShouldBe("Acceptance");

        // Nothing failed, so failing_spec says so rather than handing over an Acceptance spec as red.
        parse(MonitorTools.FailingSpec(_registry, _rows, new Bobcat.Ui.EventModel.EventModelStore(_dataPath), runId.ToString()))
            .GetProperty("message").GetString().ShouldBe("nothing failed in this run");
    }
}
