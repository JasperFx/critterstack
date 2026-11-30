using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Runs;
using Stoat.Coordination.Runs;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Runs;

namespace Stoat.Tests;

/// <summary>
/// Each theory / [TestCase] / [DataRow] row is its own specification (bobcat#569), naming
/// the method's identity in <c>ParentSpecId</c>. The Event Model and the plan still bind the method,
/// so the parent is satisfied when every row passed and failed when any row failed, and rows are
/// grouped by that field, never by parsing an identity. Each test is named for the wrong answer it
/// refuses.
/// </summary>
public class TheoryRowTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private const string Parent = "Discounts/Discount is applied";
    private const string Gold = "Discounts/Discount is applied (amount: 100, tier: Gold)";
    private const string Silver = "Discounts/Discount is applied (amount: 50, tier: Silver)";
    private const string Bronze = "Discounts/Discount is applied [bronze customer]";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"stoat-rows-{Guid.NewGuid():N}");
    private readonly MonitorRunRegistry _registry;
    private readonly RunRows _rows = new();

    // What the console's ingest feeds both: the registry, and the facts its projection drops (RunRows).
    private void recordEvents(IReadOnlyList<MonitorEvent> events)
    {
        _registry.Record(events);
        _rows.Observe(events);
    }
    private readonly EventModelStore _store;

    public TheoryRowTests()
    {
        _registry = new MonitorRunRegistry(_dataPath);
        _store = new EventModelStore(_dataPath);
    }

    public void Dispose()
    {
        _registry.Dispose();
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static JsonElement parse(string json) => JsonDocument.Parse(json).RootElement;

    // ------------------------------------------------------------------- the slice gate

    private const string SlicePlan =
        """
        schema: 1
        plan: shop
        nodes:
          - id: discounts
            kind: slice
            pattern: command
            specs: [Discounts/Discount is applied]
        """;

    private static NodeStatusView slice(params SpecVerdict[] verdicts)
    {
        var specs = new SpecEvidenceCache();
        specs.Upsert(new SpecEvidenceObservation(verdicts, null, Noon));
        var plan = new RegisteredPlan("shop", PlanSource.Store, PlanParser.Parse(SlicePlan).Document, null, Noon, []);
        return PlanStatus.For(plan, ObservationStores.Empty() with { Specs = specs }).Nodes.Single();
    }

    private static SpecVerdict row(string identity, string outcome, int minute = 0, string? tag = null)
        => new(identity, outcome, Guid.NewGuid(), Noon.AddMinutes(minute), tag, Parent);

    [Fact]
    public void a_theory_whose_rows_all_passed_satisfies_the_slice_that_binds_its_method()
    {
        var node = slice(row(Gold, "CleanPass"), row(Silver, "PassOnRetry"), row(Bronze, "CleanPass"));

        node.Status.ShouldBe("done");
        node.Detail.ShouldBe("all 1 specs green (1 on retry)");
    }

    [Fact]
    public void one_failed_row_fails_the_method_rather_than_hiding_among_passing_rows()
    {
        var node = slice(row(Gold, "CleanPass"), row(Silver, "Failed"), row(Bronze, "CleanPass"));

        node.Status.ShouldBe("failed");
        node.Detail.ShouldBe($"1 of 1 specs failing: {Parent}");
    }

    [Fact]
    public void an_acceptance_row_not_yet_passing_leaves_the_method_waiting()
    {
        slice(row(Gold, "CleanPass"), row(Silver, "AcceptanceFailing")).Status.ShouldBe("waiting");
    }

    [Fact]
    public void a_row_looking_identity_without_a_parent_is_never_parsed_into_the_method()
    {
        // The identity reads like a row of the bound method, but nothing SAID so: no ParentSpecId.
        var lookalike = new SpecVerdict(Gold, "CleanPass", Guid.NewGuid(), Noon);

        slice(lookalike).Status.ShouldBe("waiting");
    }

    [Fact]
    public void the_methods_history_continues_through_its_rows_rather_than_reading_as_a_new_spec()
    {
        // Red as a whole method yesterday, green as rows today: the rows are newer, so the method is green.
        var before = new SpecVerdict(Parent, "Failed", Guid.NewGuid(), Noon.AddDays(-1));
        slice(before, row(Gold, "CleanPass"), row(Silver, "CleanPass")).Status.ShouldBe("done");

        // And a whole-method verdict newer than every row still speaks for it.
        var after = new SpecVerdict(Parent, "Failed", Guid.NewGuid(), Noon.AddDays(1));
        slice(after, row(Gold, "CleanPass")).Status.ShouldBe("failed");
    }

    [Fact]
    public void a_row_another_nodes_agent_ran_never_speaks_for_this_nodes_method()
    {
        // The run-tag rule, per row: a run tagged for another node is evidence about a different tree.
        var node = slice(row(Gold, "CleanPass"), row(Silver, "CleanPass"), row(Silver, "Failed", minute: 5, tag: "shop/other"));

        node.Status.ShouldBe("done");
    }

    // ------------------------------------------------------------------- from a run to the evidence

    private Guid recordTheoryRun(string silverOutcome = "Failed", bool silverRetried = false)
    {
        var runId = Guid.NewGuid();
        var events = new List<MonitorEvent>
        {
            new RunStarted(runId, "Shop.Specs", "/repo", "main", "in-process", Noon, 4),
            new ScenarioStarted(runId, Gold, "Discounts", "Discount is applied (amount: 100, tier: Gold)", 1, Noon, ParentSpecId: Parent),
            new ScenarioFinished(runId, Gold, "CleanPass", 1, 5, null, At: Noon.AddSeconds(1), ParentSpecId: Parent),
            new ScenarioStarted(runId, Silver, "Discounts", "Discount is applied (amount: 50, tier: Silver)", 1, Noon, ParentSpecId: Parent)
        };
        if (silverRetried) events.Add(new RetryScheduled(runId, Silver, 2, "RetryInProcess", "slow pricing"));
        events.AddRange(
        [
            new StepStarted(runId, Silver, "s1", "Then", "the discount is 5"),
            new StepFinished(runId, Silver, "s1", silverOutcome == "Failed" ? "failed" : "ok", 2,
                silverOutcome == "Failed" ? "expected 5 but was 0" : null),
            new ScenarioFinished(runId, Silver, silverOutcome, silverRetried ? 2 : 1, 5,
                silverOutcome == "Failed" ? "expected 5 but was 0" : null, At: Noon.AddSeconds(2), ParentSpecId: Parent),
            new ScenarioStarted(runId, "Discounts/No discount for a new customer", "Discounts", "No discount for a new customer", 1, Noon),
            new ScenarioFinished(runId, "Discounts/No discount for a new customer", "CleanPass", 1, 5, null, At: Noon.AddSeconds(3)),
            new RunFinished(runId, silverOutcome == "Failed" ? 1 : 0, 2, silverOutcome == "Failed" ? 1 : 0, 0, 0, Noon.AddMinutes(1))
        ]);
        recordEvents(events);
        return runId;
    }

    [Fact]
    public async Task the_sweep_keeps_each_row_and_the_method_reads_their_fold()
    {
        recordTheoryRun();
        var stores = ObservationStores.Empty();
        await new BobcatPoller(new LocalRunsClient(_registry, _rows), new InMemoryObservationRecorder(stores),
            NullLogger<BobcatPoller>.Instance).SweepAsync(CancellationToken.None);

        stores.Specs.VerdictFor(Gold)!.Outcome.ShouldBe("CleanPass");
        stores.Specs.VerdictFor(Silver)!.Outcome.ShouldBe("Failed");
        stores.Specs.VerdictFor(Parent)!.Outcome.ShouldBe("Failed");
    }

    [Fact]
    public void the_rows_index_names_each_rows_method_and_nothing_for_a_plain_scenario()
    {
        // Bobcat.Ui's /api/runs/{id} carries neither a row's parentSpecId nor the folded parents (its projection keeps
        // no ParentSpecId); critterstack reads them from RunRows, which every tool below folds by.
        var runId = recordTheoryRun();

        _rows.ParentOf(runId, Gold).ShouldBe(Parent);
        _rows.ParentOf(runId, Silver).ShouldBe(Parent);
        _rows.ParentOf(runId, "Discounts/No discount for a new customer").ShouldBeNull();
    }

    [Fact]
    public void failing_tests_lists_a_theory_once_under_its_method_with_its_failing_rows_nested()
    {
        var runId = recordTheoryRun();

        var failing = parse(MonitorTools.FailingTests(_registry, _rows, runId.ToString())).GetProperty("failing");

        var entry = failing.EnumerateArray().ShouldHaveSingleItem();
        entry.GetProperty("uid").GetString().ShouldBe(Parent);
        entry.GetProperty("outcome").GetString().ShouldBe("Failed");
        entry.GetProperty("rowsTotal").GetInt32().ShouldBe(2);
        entry.GetProperty("rowsFailing").GetInt32().ShouldBe(1);
        var failedRow = entry.GetProperty("rows").EnumerateArray().ShouldHaveSingleItem();
        failedRow.GetProperty("uid").GetString().ShouldBe(Silver);
        failedRow.GetProperty("failedSteps")[0].GetProperty("errorMessage").GetString().ShouldBe("expected 5 but was 0");
    }

    [Fact]
    public void failing_spec_takes_the_methods_identity_and_hands_back_its_rows()
    {
        var runId = recordTheoryRun();
        _store.TryStore(model).ShouldBeNull();

        // Named, and as the default "first failing".
        foreach (var json in new[]
                 {
                     MonitorTools.FailingSpec(_registry, _rows, _store, runId.ToString(), Parent),
                     MonitorTools.FailingSpec(_registry, _rows, _store, runId.ToString())
                 })
        {
            var spec = parse(json);
            spec.GetProperty("uid").GetString().ShouldBe(Parent);
            spec.GetProperty("status").GetString().ShouldBe("Failed");
            spec.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("status").GetString()).ShouldBe(["CleanPass", "Failed"]);
            spec.GetProperty("failingRows").EnumerateArray().Single().GetProperty("uid").GetString().ShouldBe(Silver);
            spec.GetProperty("slices")[0].GetProperty("slice").GetString().ShouldBe("ApplyDiscount");
        }

        // A row's own detail names its method, and the slices are the method's.
        var silver = parse(MonitorTools.FailingSpec(_registry, _rows, _store, runId.ToString(), Silver));
        silver.GetProperty("parentSpecId").GetString().ShouldBe(Parent);
        silver.GetProperty("slices")[0].GetProperty("slice").GetString().ShouldBe("ApplyDiscount");
    }

    [Fact]
    public void the_flaky_ledger_keeps_a_theorys_flaky_rows_under_its_method()
    {
        var runId = recordTheoryRun(silverOutcome: "PassOnRetry", silverRetried: true);

        var entry = parse(MonitorTools.FlakyLedger(_registry, _rows, runId.ToString())).EnumerateArray().ShouldHaveSingleItem();

        entry.GetProperty("uid").GetString().ShouldBe(Parent);
        entry.GetProperty("outcome").GetString().ShouldBe("PassOnRetry");
        entry.GetProperty("retryReasons").EnumerateArray().Select(x => x.GetString()).ShouldBe(["slow pricing"]);
        entry.GetProperty("rows").EnumerateArray().Single().GetProperty("uid").GetString().ShouldBe(Silver);
    }

    [Fact]
    public void slice_coverage_reads_a_bound_method_through_its_rows_instead_of_as_no_evidence()
    {
        recordTheoryRun();
        _store.TryStore(model).ShouldBeNull();

        var slice = parse(MonitorTools.SliceCoverage(_store, _registry, _rows)).GetProperty("slices").EnumerateArray().Single();

        slice.GetProperty("gap").ValueKind.ShouldBe(JsonValueKind.Null);
        var spec = slice.GetProperty("specs").EnumerateArray().Single();
        spec.GetProperty("identity").GetString().ShouldBe(Parent);
        spec.GetProperty("lastOutcome").GetString().ShouldBe("Failed");
        spec.GetProperty("rows").EnumerateArray().Select(x => x.GetProperty("identity").GetString()).ShouldBe([Gold, Silver]);
    }

    [Fact]
    public void run_status_names_each_rows_method_and_lists_the_folded_methods()
    {
        var runId = recordTheoryRun(silverOutcome: "CleanPass");

        var status = parse(MonitorTools.RunStatus(_registry, _rows, runId.ToString()));

        status.GetProperty("scenarios").EnumerateArray().Single(x => x.GetProperty("uid").GetString() == Gold)
            .GetProperty("parentSpecId").GetString().ShouldBe(Parent);
        var parent = status.GetProperty("parents").EnumerateArray().Single();
        parent.GetProperty("identity").GetString().ShouldBe(Parent);
        parent.GetProperty("outcome").GetString().ShouldBe("CleanPass");
    }

    private const string model =
        """
        {
          "name": "Shop",
          "slices": [
            {
              "name": "ApplyDiscount",
              "domain": "Pricing",
              "pattern": "Command",
              "emittedEvents": [],
              "projectionTypes": [],
              "readModelTypes": [],
              "specifications": [{ "identity": "Discounts/Discount is applied", "resolvedTypes": [] }]
            }
          ]
        }
        """;
}
