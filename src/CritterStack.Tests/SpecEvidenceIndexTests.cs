using System.Diagnostics;
using Shouldly;
using CritterStack.Coordination.Bobcat;

namespace CritterStack.Tests;

/// <summary>
/// critterstack#19: <c>VerdictFor</c> reads verdicts through an index by identity and by parent, built
/// once per filled cache, where it used to scan every stored verdict twice per bound spec. Each test is
/// named for the wrong answer a stale or partial index would give.
/// </summary>
public class SpecEvidenceIndexTests
{
    private const string Method = "Discounts/Discount is applied";
    private const string RowA = "Discounts/Discount is applied (tier: Gold)";
    private const string RowB = "Discounts/Discount is applied (tier: Silver)";
    private const string Other = "Discounts/Discount is refused";

    private static DateTimeOffset At(int minute) => new(2026, 11, 30, 12, minute, 0, TimeSpan.Zero);

    private static SpecEvidenceObservation Observed(params SpecVerdict[] verdicts) => new(verdicts, null, At(59));

    private static SpecVerdict Verdict(string identity, string outcome, int minute, string? tag = null, string? parent = null)
        => new(identity, outcome, Guid.NewGuid(), At(minute), tag, parent);

    [Fact]
    public void a_verdict_upserted_after_a_read_is_never_missed_by_the_index_built_for_that_read()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(Other, "CleanPass", 1)));

        cache.VerdictFor(Method).ShouldBeNull();

        cache.Upsert(Observed(Verdict(Other, "CleanPass", 1), Verdict(Method, "CleanPass", 2)));

        cache.VerdictFor(Method)!.Green.ShouldBeTrue();
        cache.VerdictFor(Other)!.Green.ShouldBeTrue();
    }

    [Fact]
    public void a_replaced_verdict_is_read_as_the_new_one_never_the_one_it_replaced()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(Method, "CleanPass", 1)));
        cache.VerdictFor(Method)!.Green.ShouldBeTrue();

        cache.Upsert(Observed(Verdict(Method, "Failed", 5)));

        cache.VerdictFor(Method)!.Green.ShouldBeFalse();
        cache.VerdictFor(Method)!.Outcome.ShouldBe("Failed");
    }

    [Fact]
    public void a_verdict_dropped_by_a_later_upsert_is_never_still_answered_from_the_index()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(Method, "CleanPass", 1)));
        cache.VerdictFor(Method).ShouldNotBeNull();

        cache.Upsert(Observed());

        cache.VerdictFor(Method).ShouldBeNull();
    }

    [Fact]
    public void a_theory_row_arriving_in_a_later_upsert_joins_the_methods_verdict()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(RowA, "CleanPass", 2, parent: Method)));
        cache.VerdictFor(Method)!.Green.ShouldBeTrue();

        cache.Upsert(Observed(
            Verdict(RowA, "CleanPass", 2, parent: Method),
            Verdict(RowB, "Failed", 3, parent: Method)));

        var folded = cache.VerdictFor(Method)!;
        folded.Identity.ShouldBe(Method);
        folded.Green.ShouldBeFalse();
        folded.Parent.ShouldBeNull();
    }

    [Fact]
    public void a_row_is_never_found_under_a_method_it_does_not_name()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(RowA, "CleanPass", 2, parent: Method)));

        cache.VerdictFor(Other).ShouldBeNull();
        // A row is found by its own identity too, as a verdict like any other.
        cache.VerdictFor(RowA)!.Identity.ShouldBe(RowA);
    }

    [Fact]
    public void a_verdict_with_no_parent_is_never_indexed_as_a_row_of_anything()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(Method, "Failed", 1), Verdict(Other, "CleanPass", 2)));

        cache.VerdictFor(Method)!.Outcome.ShouldBe("Failed");
        cache.VerdictFor(Other)!.Outcome.ShouldBe("CleanPass");
    }

    [Fact]
    public void an_identity_with_no_verdicts_is_unknown_in_a_cache_that_holds_others()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(Verdict(Method, "CleanPass", 1), Verdict(RowA, "CleanPass", 2, parent: Method)));

        cache.VerdictFor("Discounts/Never run").ShouldBeNull();
        cache.VerdictFor("Discounts/Never run", "shop", "discounts").ShouldBeNull();
    }

    [Fact]
    public void the_tag_rules_still_decide_among_the_indexed_verdicts()
    {
        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(
            Verdict(Method, "CleanPass", 10, "shop/discounts"),
            Verdict(Method, "Failed", 12, "shop/refunds"),
            Verdict(Method, "Failed", 1)));

        cache.VerdictFor(Method, "shop", "discounts")!.Green.ShouldBeTrue();
        cache.VerdictFor(Method, "shop", "other")!.Outcome.ShouldBe("Failed");
        cache.VerdictFor(Method)!.Outcome.ShouldBe("Failed");
    }

    [Fact]
    public void many_lookups_over_many_verdicts_never_cost_a_scan_of_the_store_each()
    {
        // 200,000 verdicts and 5,000 lookups is two billion comparisons for a scan per lookup (seconds);
        // an index answers them in milliseconds, so the bound is generous and still fails a scan.
        var verdicts = Enumerable.Range(0, 200_000)
            .Select(i => Verdict($"Feature{i % 500}/Scenario {i}", "CleanPass", i % 50))
            .ToArray();

        var cache = new SpecEvidenceCache();
        cache.Upsert(Observed(verdicts));

        var watch = Stopwatch.StartNew();
        var found = 0;
        for (var i = 0; i < 5_000; i++)
        {
            if (cache.VerdictFor($"Feature{i % 500}/Scenario {i}") is not null) found++;
        }

        watch.Stop();

        found.ShouldBe(5_000);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(3));
    }
}
