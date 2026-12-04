using System.Text.Json;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;
using CritterStack.Coordination.Runs;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#60: with run settling on (bobcat#886, <c>Monitor:SettleSeconds</c>), a finished run keeps only its
/// <see cref="RunProjection.Outcomes"/> in memory and reads its detail back from its archive. Everything critterstack reads off a
/// finished run reads the same before and after it settles: its failing tests, its spec evidence, a gate's verdict and the run
/// tools' answers.
/// </summary>
public class RunSettlingTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private const string WholeGatePlan =
        """
        schema: 1
        plan: epic
        nodes:
          - id: suite-green
            kind: test-run-gate
        """;

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-settle-{Guid.NewGuid():N}");
    private readonly FakeTimeProvider _time = new(Noon);
    private readonly MonitorRunRegistry _registry;
    private readonly Guid _run = Guid.NewGuid();

    private const string Parent = "Discounts/Discount is applied";
    private const string Gold = "Discounts/Discount is applied (tier: Gold)";
    private const string Silver = "Discounts/Discount is applied (tier: Silver)";

    public RunSettlingTests()
    {
        _registry = new MonitorRunRegistry(_dataPath, time: _time, settleAfter: TimeSpan.FromSeconds(30));
        _registry.Record(
        [
            new RunStarted(_run, "Shop.Specs", "/repo", "main", "in-process", Noon, 5, Tag: RunTag.For("epic", "suite-green")),
            new ScenarioStarted(_run, "Orders/Placing an order", "Orders", "Placing an order", 1, Noon),
            new ScenarioFinished(_run, "Orders/Placing an order", "CleanPass", 1, 5, null, At: Noon.AddSeconds(1)),
            new ScenarioStarted(_run, "Orders/Cancelling an order", "Orders", "Cancelling an order", 1, Noon),
            new StepStarted(_run, "Orders/Cancelling an order", "s1", "Then", "the order is cancelled"),
            new StepFinished(_run, "Orders/Cancelling an order", "s1", "failed", 2, "expected Cancelled but was Placed"),
            new ScenarioFinished(_run, "Orders/Cancelling an order", "Failed", 1, 5, null, At: Noon.AddSeconds(2)),
            new ScenarioStarted(_run, "Orders/Refunding an order", "Orders", "Refunding an order", 1, Noon),
            new RetryScheduled(_run, "Orders/Refunding an order", 2, "RetryInProcess", "slow payments"),
            new ScenarioStarted(_run, "Orders/Refunding an order", "Orders", "Refunding an order", 2, Noon),
            new ScenarioFinished(_run, "Orders/Refunding an order", "PassOnRetry", 2, 9, null, At: Noon.AddSeconds(3)),
            new ScenarioStarted(_run, Gold, "Discounts", "Discount is applied (tier: Gold)", 1, Noon, ParentSpecId: Parent),
            new ScenarioFinished(_run, Gold, "CleanPass", 1, 5, null, At: Noon.AddSeconds(4), ParentSpecId: Parent),
            new ScenarioStarted(_run, Silver, "Discounts", "Discount is applied (tier: Silver)", 1, Noon, ParentSpecId: Parent),
            new ScenarioFinished(_run, Silver, "Failed", 1, 5, "expected 5 but was 0", At: Noon.AddSeconds(5), ParentSpecId: Parent),
            new RunFinished(_run, 1, 2, 2, 1, 0, Noon.AddSeconds(6))
        ]);
    }

    public void Dispose()
    {
        _registry.Dispose();
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    /// <summary>Everything critterstack reads off the finished run, as text so a difference shows whole.</summary>
    private async Task<string> readEverythingAsync()
    {
        var client = new LocalRunsClient(_registry);
        var board = await client.FetchBoardAsync(CancellationToken.None);
        var evidence = BobcatPoller.Evidence(board);
        var failing = _registry.Read(_run, GateFailures.From)!;

        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(board.Select(x => x.Run).ToList(), null, Noon));
        var plan = new RegisteredPlan("epic", PlanSource.Store, PlanParser.Parse(WholeGatePlan).Document, null, Noon, []);
        var gate = PlanStatus.For(plan, ObservationStores.Empty() with
        {
            GitHub = new GitHubStatusCache(),
            Runs = observed,
            FailingTests = new FailingTestCache(runId => _registry.Read(runId, GateFailures.From))
        }).Nodes.Single(x => x.Id == "suite-green");

        return JsonSerializer.Serialize(new
        {
            run = board.Single().Run,
            scenarios = board.Single().Scenarios,
            evidence = evidence.Verdicts,
            failing,
            gate = new { gate.Status, gate.Detail, gate.Failure, gate.FailedTests, gate.Failing },
            failingTests = await MonitorTools.FailingTests(_registry, _run.ToString()),
            failingSpec = await MonitorTools.FailingSpec(_registry, new Bobcat.Ui.EventModel.EventModelStore(_dataPath), _run.ToString()),
            flaky = MonitorTools.FlakyLedger(_registry),
            runs = MonitorTools.ListRuns(_registry),
            ctrf = await MonitorTools.ExportRun(_registry, _run.ToString())
        });
    }

    [Fact]
    public async Task a_settled_run_reads_back_its_failing_tests_spec_evidence_and_gate_verdict_unchanged()
    {
        var before = await readEverythingAsync();

        // Quiet past the grace period: the registry keeps only the run's outcomes in memory.
        _time.Advance(TimeSpan.FromMinutes(2));
        _registry.SettleQuietRuns().ShouldContain(_run);
        _registry.Read(_run, r => (object)r.HasDetail).ShouldBe(false);

        var after = await readEverythingAsync();

        after.ShouldBe(before);
        before.ShouldContain("Orders/Cancelling an order");
        before.ShouldContain("expected Cancelled but was Placed");
        before.ShouldContain("slow payments");
    }

    [Fact]
    public async Task a_settled_runs_failing_spec_still_has_its_steps()
    {
        _time.Advance(TimeSpan.FromMinutes(2));
        _registry.SettleQuietRuns().ShouldContain(_run);

        var spec = JsonDocument.Parse(await MonitorTools.FailingSpec(_registry, new Bobcat.Ui.EventModel.EventModelStore(_dataPath),
            _run.ToString(), "Orders/Cancelling an order")).RootElement;
        spec.GetProperty("steps").EnumerateArray().Single().GetProperty("errorMessage").GetString()
            .ShouldBe("expected Cancelled but was Placed");
    }
}
