using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;

namespace CritterStack.Tests;

/// <summary>
/// The slice-node derivation. A slice node's done-evidence is its bound specification
/// identities ({Feature}/{Scenario}) each observed green — accumulated across runs, never
/// asserted, never correlated by run tag. Each test is named for the wrong answer it refuses.
/// </summary>
public class SliceGateTests
{
    private readonly SpecEvidenceCache _specs = new();

    private const string SlicePlan =
        """
        schema: 1
        plan: crush
        nodes:
          - id: swipe-on-dog
            kind: slice
            pattern: command
            domain: Discovery
            specs:
              - Swiping/A like is recorded
              - Swiping/A pass is recorded without a like
          - id: detect-mutual-match
            kind: slice
            slice: DetectMutualMatch
            pattern: automation
            specs: [Swiping/A mutual like produces a match]
            depends_on: [swipe-on-dog]
          - id: someday-slice
            kind: slice
            pattern: view
        """;

    private PlanStatusView status()
    {
        var result = PlanParser.Parse(SlicePlan);
        result.Errors.ShouldBeEmpty();
        var plan = new RegisteredPlan("crush", PlanSource.Store, result.Document, null, DateTimeOffset.UtcNow, []);
        return PlanStatus.For(plan, ObservationStores.Empty() with { Specs = _specs });
    }

    private void observe(params SpecVerdict[] verdicts)
        => _specs.Upsert(new SpecEvidenceObservation(verdicts, null, DateTimeOffset.UtcNow));

    private static SpecVerdict green(string identity, string outcome = "CleanPass")
        => new(identity, outcome, Guid.NewGuid(), DateTimeOffset.UtcNow);

    [Fact]
    public void the_slice_name_defaults_to_the_node_id_and_the_pattern_parses()
    {
        var node = PlanParser.Parse(SlicePlan).Document!.FindNode("swipe-on-dog")!;

        node.Slice.ShouldBe("swipe-on-dog");
        node.Pattern.ShouldBe(SlicePatternKind.Command);
        node.Domain.ShouldBe("Discovery");

        // And an explicit slice name is the merge key, not the id.
        PlanParser.Parse(SlicePlan).Document!.FindNode("detect-mutual-match")!.Slice.ShouldBe("DetectMutualMatch");
    }

    [Fact]
    public void a_slice_with_no_bound_specs_is_unrealized_because_nothing_can_ever_prove_it()
    {
        observe(green("Swiping/A like is recorded"));

        var node = status().Nodes.Single(x => x.Id == "someday-slice");
        node.Status.ShouldBe("unrealized");
        node.Detail.ShouldContain("no specifications bound");
    }

    [Fact]
    public void before_the_first_sweep_a_slice_is_unknown_not_waiting_and_still_ready_to_build()
    {
        var node = status().Nodes.Single(x => x.Id == "swipe-on-dog");

        // "We have not looked" and "the specs have not run" are different facts — and an
        // unreachable evidence source must not stop an agent from BUILDING the slice.
        node.Status.ShouldBe("unknown");
        node.Ready.ShouldBeTrue();
    }

    [Fact]
    public void an_unreachable_bobcat_is_unknown_with_the_reason_never_waiting()
    {
        _specs.Upsert(new SpecEvidenceObservation([], "connection refused", DateTimeOffset.UtcNow));

        var node = status().Nodes.Single(x => x.Id == "swipe-on-dog");
        node.Status.ShouldBe("unknown");
        node.Detail.ShouldContain("connection refused");
    }

    [Fact]
    public void unproven_specs_leave_the_slice_waiting_and_name_exactly_which_ones()
    {
        observe(green("Swiping/A like is recorded"));

        var node = status().Nodes.Single(x => x.Id == "swipe-on-dog");
        node.Status.ShouldBe("waiting");
        node.Detail.ShouldBe("1 of 2 specs unproven: Swiping/A pass is recorded without a like");
    }

    [Fact]
    public void one_failing_spec_fails_the_slice_even_while_others_are_green()
    {
        observe(
            green("Swiping/A like is recorded"),
            new SpecVerdict("Swiping/A pass is recorded without a like", "Failed", Guid.NewGuid(), DateTimeOffset.UtcNow));

        var node = status().Nodes.Single(x => x.Id == "swipe-on-dog");
        node.Status.ShouldBe("failed");
        node.Detail.ShouldContain("Swiping/A pass is recorded without a like");
    }

    [Fact]
    public void all_specs_green_is_done_and_a_retried_pass_counts_but_stays_named()
    {
        observe(
            green("Swiping/A like is recorded"),
            green("Swiping/A pass is recorded without a like", outcome: "PassOnRetry"));

        var node = status().Nodes.Single(x => x.Id == "swipe-on-dog");
        node.Status.ShouldBe("done");
        node.Detail.ShouldBe("all 2 specs green (1 on retry)");
    }

    [Fact]
    public void a_done_slice_unblocks_its_dependents()
    {
        observe(
            green("Swiping/A like is recorded"),
            green("Swiping/A pass is recorded without a like"));

        var view = status();
        view.Nodes.Single(x => x.Id == "swipe-on-dog").Status.ShouldBe("done");

        // detect-mutual-match is waiting on evidence, but its dependency is satisfied — so it
        // is ready work.
        var automation = view.Nodes.Single(x => x.Id == "detect-mutual-match");
        automation.Status.ShouldBe("waiting");
        automation.Ready.ShouldBeTrue();
    }

    [Fact]
    public void slice_fields_are_refused_on_every_other_kind()
    {
        var result = PlanParser.Parse(
            """
            schema: 1
            plan: bad
            nodes:
              - id: gate
                kind: test-run-gate
                specs: [Some/Spec]
              - id: work
                kind: issue
                repo: JasperFx/bobcat
                pattern: command
            """);

        result.Errors.ShouldContain(x => x.Contains("gate") && x.Contains("'specs' does not apply"));
        result.Errors.ShouldContain(x => x.Contains("work") && x.Contains("'pattern' does not apply"));
    }

    [Fact]
    public void a_slice_without_a_pattern_does_not_parse()
    {
        var result = PlanParser.Parse(
            """
            schema: 1
            plan: bad
            nodes:
              - id: mystery
                kind: slice
            """);

        result.Errors.ShouldContain(x => x.Contains("slice nodes need a 'pattern'"));
    }

    [Fact]
    public void evidence_change_detection_ignores_rerun_churn_but_hears_a_verdict_change()
    {
        var first = new SpecEvidenceObservation(
            [new SpecVerdict("F/S", "CleanPass", Guid.NewGuid(), DateTimeOffset.UtcNow)],
            null, DateTimeOffset.UtcNow);
        var rerun = new SpecEvidenceObservation(
            [new SpecVerdict("F/S", "CleanPass", Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(5))],
            null, DateTimeOffset.UtcNow.AddMinutes(5));
        var regressed = new SpecEvidenceObservation(
            [new SpecVerdict("F/S", "Failed", Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(9))],
            null, DateTimeOffset.UtcNow.AddMinutes(9));

        // A re-run re-proving the same verdict is not news; a changed outcome is exactly the news.
        first.SameAs(rerun).ShouldBeTrue();
        first.SameAs(regressed).ShouldBeFalse();
    }
}
