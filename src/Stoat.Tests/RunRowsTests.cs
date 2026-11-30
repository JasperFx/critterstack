using System.Text;
using System.Text.Json;
using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Shouldly;
using Stoat.Coordination.Runs;

namespace Stoat.Tests;

/// <summary>
/// The facts Bobcat.Ui's run projection drops (a theory row's method, an Acceptance spec's lifecycle, the publisher's
/// acceptance count), read from the same wire the console folds: an ingest batch, and a run's archive after a restart.
/// </summary>
public class RunRowsTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Parent = "Discounts/Discount is applied";
    private const string Gold = "Discounts/Discount is applied (tier: Gold)";

    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"critterstack-rows-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private static MonitorEvent[] run(Guid id) =>
    [
        new RunStarted(id, "Shop.Specs", "/repo", null, "in-process", Noon, 2),
        new ScenarioStarted(id, Gold, "Discounts", "Discount is applied (tier: Gold)", 1, Noon, ParentSpecId: Parent),
        new ScenarioFinished(id, Gold, "CleanPass", 1, 5, null, ParentSpecId: Parent),
        new ScenarioStarted(id, "Cart/Applying a coupon", "Cart", "Applying a coupon", 1, Noon),
        new ScenarioFinished(id, "Cart/Applying a coupon", "AcceptanceFailing", 1, 5, "not yet", Lifecycle: "Acceptance"),
        new RunFinished(id, 0, 1, 0, 0, 0, Noon.AddMinutes(1), AcceptanceFailing: 1, DroppedEvents: 3)
    ];

    [Fact]
    public void a_row_names_its_method_and_a_plain_scenario_names_none()
    {
        var id = Guid.NewGuid();
        var rows = new RunRows();
        rows.Observe(run(id));

        rows.ParentOf(id, Gold).ShouldBe(Parent);
        rows.ParentOf(id, "Cart/Applying a coupon").ShouldBeNull();
        rows.LifecycleOf(id, "Cart/Applying a coupon").ShouldBe("Acceptance");
        rows.AcceptanceFailingOf(id).ShouldBe(1);
        rows.DroppedEventsOf(id).ShouldBe(3);
    }

    [Fact]
    public void a_run_that_reports_no_count_counts_the_acceptance_failing_scenarios_the_console_saw()
    {
        using var registry = new MonitorRunRegistry(_dataPath);
        var id = Guid.NewGuid();
        var events = run(id)[..^1];
        registry.Record(events);
        var rows = new RunRows();
        rows.Observe(events);

        registry.Read(id, x => new RunRows().AcceptanceFailingCount(x)?.ToString()).ShouldBe("1");
        registry.Read(id, x => rows.AcceptanceFailingCount(x)?.ToString()).ShouldBe("1");
    }

    [Fact]
    public void an_archive_read_after_a_restart_gives_back_the_same_rows()
    {
        var id = Guid.NewGuid();
        using (var first = new MonitorRunRegistry(_dataPath)) first.Record(run(id));

        using var registry = new MonitorRunRegistry(_dataPath);
        var rows = new RunRows();
        rows.Observe(RunRowsIngestTap.ReadArchive(registry.ReadArchive(id)!));

        rows.ParentOf(id, Gold).ShouldBe(Parent);
        rows.AcceptanceFailingOf(id).ShouldBe(1);
    }

    [Fact]
    public void an_archive_line_this_build_cannot_read_is_skipped_and_the_rest_still_read()
    {
        var id = Guid.NewGuid();
        var lines = run(id).Select(e => JsonSerializer.Serialize(e, RunRowsIngestTap.Wire)).ToList();
        lines.Insert(2, """{"type":"run_tempo","runId":"00000000-0000-0000-0000-000000000000"}""");
        lines.Insert(3, "{ torn");

        var rows = new RunRows();
        rows.Observe(RunRowsIngestTap.ReadArchive(Encoding.UTF8.GetBytes(string.Join("\n", lines))));

        rows.ParentOf(id, Gold).ShouldBe(Parent);
        rows.AcceptanceFailingOf(id).ShouldBe(1);
    }

    [Fact]
    public void a_forgotten_run_says_nothing()
    {
        var id = Guid.NewGuid();
        var rows = new RunRows();
        rows.Observe(run(id));

        rows.Forget(id);

        rows.ParentOf(id, Gold).ShouldBeNull();
        rows.AcceptanceFailingOf(id).ShouldBeNull();
    }
}
