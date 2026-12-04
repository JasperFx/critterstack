using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.Bobcat;
using CritterStack.Coordination.Gates;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// A done gate says the commit it proved, and a person asking for it to be verified again makes a pass from
/// before the request stale.
/// </summary>
public class GateStalenessTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private const string GatePlan =
        """
        schema: 1
        plan: outbox
        nodes:
          - id: branch-green
            kind: test-run-gate
            reverify: on-branch-change
          - id: slice-green
            kind: test-run-gate
          - id: pr
            kind: test-run-gate
            depends_on: [branch-green]
        """;

    private static GateEvidence passedAt(string node, string commit, DateTimeOffset finished, bool dirty = false) => new()
    {
        Id = GateEvidence.KeyFor("outbox", node),
        Runs = new() { [""] = new GateRun(Guid.NewGuid(), null, "dotnet test", commit, dirty, "box", finished.AddMinutes(-5), finished, 0) }
    };

    private static IReadOnlyList<NodeStatusView> derive(AgentApproval? asked = null, bool dirty = false)
    {
        var document = PlanParser.Parse(GatePlan).Document!;
        if (asked is not null) document = document with { ReverifyRequested = new Dictionary<string, AgentApproval> { ["branch-green"] = asked } };

        var stores = ObservationStores.Empty() with
        {
            Runs = observed(),
            Gates = new GateEvidenceCache([passedAt("branch-green", "abc1234def", Noon), passedAt("slice-green", "abc1234def", Noon, dirty)], Noon.AddHours(1))
        };
        return PlanStatus.For(new RegisteredPlan("outbox", PlanSource.Store, document, null, Noon, []), stores).Nodes;

        static BobcatStatusCache observed()
        {
            var runs = new BobcatStatusCache();
            runs.Upsert(new BobcatObservation([], null, Noon));
            return runs;
        }
    }

    [Fact]
    public void a_gate_says_the_commit_it_proved_and_whether_the_tree_was_dirty()
    {
        var clean = derive().Single(x => x.Id == "slice-green");
        clean.Status.ShouldBe("done");
        clean.Proof.ShouldBe(new GateProofView("abc1234def", false));
        clean.Proof!.Describe().ShouldBe("proven at abc1234");

        // A dirty pass is not done at all, and still says what it proved.
        var dirty = derive(dirty: true).Single(x => x.Id == "slice-green");
        dirty.Status.ShouldBe("stale");
        dirty.ProvenAt.ShouldBeNull();
        dirty.Proof.ShouldBe(new GateProofView("abc1234def", true));
        dirty.Proof!.Describe().ShouldBe("proven at abc1234 · dirty");
        dirty.Detail.ShouldStartWith("stale — proven at abc1234 · dirty: it passed with uncommitted changes in the tree");
    }

    [Fact]
    public void a_person_asking_after_the_last_pass_makes_it_stale_and_a_pass_after_that_is_done_again()
    {
        var nodes = derive(asked: new AgentApproval("jeremy", Noon.AddMinutes(1)));
        var gate = nodes.Single(x => x.Id == "branch-green");
        gate.Detail.ShouldBe("stale — jeremy asked for it to be verified again; its last pass is from before that");
        gate.Ready.ShouldBeTrue();
        nodes.Single(x => x.Id == "pr").Ready.ShouldBeFalse();

        derive(asked: new AgentApproval("jeremy", Noon.AddMinutes(-1))).Single(x => x.Id == "branch-green").Status.ShouldBe("done");
    }

    [Fact]
    public void reverify_is_for_gates_and_has_one_word()
    {
        PlanParser.Parse("schema: 1\nplan: p\nnodes:\n  - id: s\n    kind: slice\n    pattern: command\n    reverify: on-branch-change\n")
            .Errors.ShouldContain(x => x.Contains("'reverify' is for test-run-gate nodes"));
        PlanParser.Parse("schema: 1\nplan: p\nnodes:\n  - id: g\n    kind: test-run-gate\n    reverify: always\n")
            .Errors.ShouldContain(x => x.Contains("reverify 'always' is not one of: on-branch-change"));
    }
}
