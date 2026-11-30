using Stoat.Console.Contracts;
using Stoat.Console.Runs;
using Shouldly;

namespace Stoat.Console.Tests;

/// <summary>
/// The run console's half of stoat#133 (Acceptance) and stoat#134 (theory rows): what the fold keeps,
/// how rows fold into their method's verdict, and what the exports call a spec that is not yet passing.
/// </summary>
public class AcceptanceAndRowProjectionTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid run = Guid.NewGuid();
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"stoat-rows-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    [Theory]
    [InlineData(new[] { "CleanPass", "CleanPass" }, "CleanPass")]
    [InlineData(new[] { "CleanPass", "PassOnRetry" }, "PassOnRetry")]
    [InlineData(new[] { "CleanPass", "Failed", "PassOnRetry" }, "Failed")]
    [InlineData(new[] { "Aborted", "CleanPass" }, "Aborted")]
    [InlineData(new[] { "Aborted", "Failed" }, "Failed")]
    [InlineData(new[] { "AcceptanceFailing", "CleanPass" }, "AcceptanceFailing")]
    [InlineData(new[] { "AcceptanceFailing", "Failed" }, "Failed")]
    public void a_parent_is_failed_when_any_row_failed_and_green_only_when_every_row_passed(string[] rows, string parent)
        => SpecOutcomes.Fold(rows).ShouldBe(parent);

    [Fact]
    public void a_parent_with_a_row_still_running_has_no_verdict_yet()
    {
        SpecOutcomes.Fold(["CleanPass", null]).ShouldBeNull();
        SpecOutcomes.Fold([]).ShouldBeNull();
    }

    [Fact]
    public void acceptance_failing_is_neither_green_nor_a_failure()
    {
        SpecOutcomes.IsGreen("AcceptanceFailing").ShouldBeFalse();
        SpecOutcomes.IsFailure("AcceptanceFailing").ShouldBeFalse();
        SpecOutcomes.IsAcceptanceFailing("AcceptanceFailing").ShouldBeTrue();
    }

    private RunProjection fold(params MonitorEvent[] events)
    {
        var projection = new RunProjection(run);
        foreach (var e in events) projection.Apply(e);
        return projection;
    }

    [Fact]
    public void the_fold_keeps_the_lifecycle_the_parent_and_the_runs_count()
    {
        var projection = fold(
            new RunStarted(run, "Shop.Specs", "/repo", null, "in-process", Noon, 2),
            new ScenarioStarted(run, "D/x (a: 1)", "D", "x (a: 1)", 1, Noon, ParentSpecId: "D/x"),
            new ScenarioFinished(run, "D/x (a: 1)", "AcceptanceFailing", 1, 5, "not yet", Lifecycle: "Acceptance"),
            new RunFinished(run, 0, 0, 0, 0, 0, Noon.AddMinutes(1), AcceptanceFailing: 1));

        var scenario = projection.Scenarios.Single();
        scenario.ParentSpecId.ShouldBe("D/x");
        scenario.Lifecycle.ShouldBe("Acceptance");
        scenario.Outcome.ShouldBe("AcceptanceFailing");
        projection.AcceptanceFailingCount.ShouldBe(1);
    }

    [Fact]
    public void a_run_from_an_older_publisher_never_reads_as_zero_acceptance_failing()
    {
        fold(new RunFinished(run, 0, 3, 0, 0, 0, Noon)).AcceptanceFailingCount.ShouldBeNull();
    }

    [Fact]
    public void rows_group_under_the_parent_they_name_and_nothing_else_is_grouped_by_its_identity()
    {
        var projection = fold(
            new ScenarioFinished(run, "D/x (a: 1)", "CleanPass", 1, 5, null, ParentSpecId: "D/x"),
            new ScenarioFinished(run, "D/x [gold]", "Failed", 1, 5, "boom", ParentSpecId: "D/x"),
            // Looks like a row of D/x, but says nothing: it stays its own specification.
            new ScenarioFinished(run, "D/x (a: 2)", "CleanPass", 1, 5, null));

        var groups = SpecOutcomes.Group(projection.Scenarios);

        groups.Select(g => g.Identity).ShouldBe(["D/x", "D/x (a: 2)"]);
        groups[0].Rows.Select(r => r.Uid).ShouldBe(["D/x (a: 1)", "D/x [gold]"]);
        groups[0].Outcome.ShouldBe("Failed");
        groups[1].HasRows.ShouldBeFalse();
        groups[1].Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public void the_exports_report_an_acceptance_spec_not_yet_passing_as_skipped_never_failed()
    {
        var projection = fold(
            new RunStarted(run, "Shop.Specs", "/repo", null, "in-process", Noon, 1),
            new ScenarioFinished(run, "Cart/Gift wrap", "AcceptanceFailing", 1, 5, "no gift wrap yet", Lifecycle: "Acceptance"),
            new RunFinished(run, 0, 0, 0, 0, 0, Noon.AddMinutes(1), AcceptanceFailing: 1));

        var ctrf = System.Text.Json.JsonDocument.Parse(CtrfExport.Render(projection)).RootElement.GetProperty("results");
        ctrf.GetProperty("summary").GetProperty("failed").GetInt32().ShouldBe(0);
        ctrf.GetProperty("summary").GetProperty("skipped").GetInt32().ShouldBe(1);
        ctrf.GetProperty("tests")[0].GetProperty("status").GetString().ShouldBe("skipped");

        var junit = JUnitExport.Render(projection);
        junit.ShouldContain("""failures="0" """.TrimEnd());
        junit.ShouldContain("""<skipped message="acceptance: failing — no gift wrap yet" />""");
    }
}
