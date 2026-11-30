using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#256 (net11 gotchas 16 and 26): a gate's pass on a dirty tree, or behind the branch it releases from, reads stale rather than
/// done unless a person accepts it as it stands; a run-backed pass still says the commit it ran on. stoat#257 (gotcha 18): after a
/// re-verify every step reads pending until it is run again, and the worker the runner relaunches is told which. Each refusal has a test
/// named for it.
/// </summary>
public class GateStalePassTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Commit = "abc1234def5678";

    private const string Plan =
        """
        schema: 1
        plan: train
        nodes:
          - id: jfx-gate
            kind: test-run-gate
            steps:
              - id: core
                run: dotnet test core
              - id: http
                run: dotnet test http
          - id: jfx-publish
            kind: person
            title: Publish JasperFx
            depends_on: [jfx-gate]
          - id: whole-gate
            kind: test-run-gate
        """;

    /// <summary>A step's exec run: started <paramref name="startedAt"/>, passed two minutes later.</summary>
    private static GateRun exec(string? step, DateTimeOffset startedAt, bool dirty = false, string commit = Commit, int exitCode = 0)
        => new(Guid.NewGuid(), step, step is null ? "dotnet test" : $"dotnet test {step}", commit, dirty, "box", startedAt, startedAt.AddMinutes(2), exitCode);

    private static GateEvidence evidence(string node, params GateRun[] runs)
        => new() { Id = GateEvidence.KeyFor("train", node), Runs = runs.ToDictionary(x => x.Step ?? "") };

    /// <summary>Both steps passed at <see cref="Commit"/>, ten minutes before noon.</summary>
    private static GateEvidence passed(bool dirty = false)
        => evidence("jfx-gate", exec("core", Noon.AddMinutes(-10), dirty), exec("http", Noon.AddMinutes(-10)));

    private static BobcatRun bobcat(string tag, DateTimeOffset startedAt)
        => new(Guid.NewGuid(), "Suite", true, false, 0, startedAt, tag, 10, 10, 10, 0, null, null);

    private static IReadOnlyList<NodeStatusView> derive(GateEvidence[]? gates = null, GateProofBehind[]? proofs = null,
        Func<PlanDocument, PlanDocument>? document = null, BobcatRun[]? runs = null)
    {
        var parsed = PlanParser.Parse(Plan).Document!;
        var observed = new BobcatStatusCache();
        observed.Upsert(new BobcatObservation(runs ?? [], null, Noon));

        var stores = ObservationStores.Empty() with
        {
            Runs = observed,
            Gates = new GateEvidenceCache(gates ?? [passed()], Noon.AddHours(1)),
            GateProofs = new GateProofCache((proofs ?? []).Select(x => ("train", x)))
        };
        return PlanStatus.For(new RegisteredPlan("train", PlanSource.Store, (document ?? (x => x))(parsed), null, Noon, []), stores).Nodes;
    }

    private static NodeStatusView node(IReadOnlyList<NodeStatusView> nodes, string id) => nodes.Single(x => x.Id == id);

    private static readonly GateProofBehind Behind = new("jfx-gate", Commit, "main", 92);

    // ------------------------------------------------------------------- stoat#256: dirty or behind is stale

    [Fact]
    public void a_gate_pass_on_a_dirty_tree_never_reads_done()
    {
        var nodes = derive([passed(dirty: true)]);
        var gate = node(nodes, "jfx-gate");

        gate.Status.ShouldBe("stale");
        gate.StalePass.ShouldBe("dirty");
        gate.Ready.ShouldBeTrue();
        gate.Detail.ShouldBe("stale — proven at abc1234 · dirty: it passed with uncommitted changes in the tree, which no commit carries; a person may accept it as it stands");
        // A relaunched worker must not read either step as done.
        gate.Steps!.Select(x => x.State).ShouldBe(["stale", "stale"]);
        node(nodes, "jfx-publish").Ready.ShouldBeFalse();
    }

    [Fact]
    public void a_gate_pass_behind_its_release_branch_never_unblocks_its_dependents()
    {
        // Measured by nobody yet: done, and the publish behind it may go.
        node(derive(), "jfx-gate").Status.ShouldBe("done");
        node(derive(), "jfx-publish").Ready.ShouldBeTrue();

        // jfx-gate on critter-stack-net11: 92 commits behind main, and jfx-publish went ready on it.
        var nodes = derive(proofs: [Behind]);
        var gate = node(nodes, "jfx-gate");

        gate.Status.ShouldBe("stale");
        gate.StalePass.ShouldBe("behind");
        gate.Ready.ShouldBeTrue();
        gate.Detail.ShouldBe("stale — proven at abc1234 · 92 behind main: main has moved 92 commits past it; a person may accept it as it stands");
        node(nodes, "jfx-publish").Ready.ShouldBeFalse();
    }

    [Fact]
    public void a_measurement_of_another_commit_never_makes_a_pass_stale()
    {
        node(derive(proofs: [Behind with { Commit = "0000000" }]), "jfx-gate").Status.ShouldBe("done");
    }

    [Fact]
    public void a_person_accepted_stale_pass_reads_done_until_a_newer_run()
    {
        var accepted = new AgentApproval("Jeremy D. Miller", Noon);
        PlanDocument accept(PlanDocument x) => x with { StalePassAccepted = new Dictionary<string, AgentApproval> { ["jfx-gate"] = accepted } };

        var nodes = derive([passed(dirty: true)], [Behind], accept);
        var gate = node(nodes, "jfx-gate");
        gate.Status.ShouldBe("done");
        gate.StalePass.ShouldBeNull();
        gate.StalePassAccepted.ShouldBe(accepted);
        gate.Detail!.ShouldEndWith("proven at abc1234 · dirty · 92 behind main, accepted as it stands by Jeremy D. Miller");
        gate.Steps!.Select(x => x.State).ShouldBe(["passed", "passed"]);
        node(nodes, "jfx-publish").Ready.ShouldBeTrue();

        // A newer run, after the acceptance, is a pass nobody accepted.
        var rerun = evidence("jfx-gate", exec("core", Noon.AddMinutes(5), dirty: true), exec("http", Noon.AddMinutes(5)));
        var after = derive([rerun], [Behind], accept);
        node(after, "jfx-gate").Status.ShouldBe("stale");
        node(after, "jfx-gate").StalePassAccepted.ShouldBeNull();
        node(after, "jfx-publish").Ready.ShouldBeFalse();
    }

    [Fact]
    public void a_behind_pass_nothing_waits_on_never_re_arms_its_gate()
    {
        // Every dependent done: the pass is said, and main moving again never sends a finished gate round once more.
        var nodes = derive(proofs: [Behind],
            document: x => x with { MarkedDone = new Dictionary<string, AgentApproval> { ["jfx-publish"] = new("Jeremy D. Miller", Noon) } });
        var gate = node(nodes, "jfx-gate");

        gate.Status.ShouldBe("done");
        gate.Proof!.Describe().ShouldBe("proven at abc1234 · 92 behind main");

        // No dependent at all, likewise.
        node(derive([evidence("whole-gate", exec(null, Noon.AddMinutes(-10)))], [Behind with { Node = "whole-gate" }]), "whole-gate")
            .Status.ShouldBe("done");
    }

    [Fact]
    public void a_dirty_pass_is_stale_even_when_nothing_waits_on_it()
    {
        // A clean re-run settles it for good, so there is no loop to stop.
        var gate = node(derive([evidence("whole-gate", exec(null, Noon.AddMinutes(-10), dirty: true))]), "whole-gate");

        gate.Status.ShouldBe("stale");
        gate.StalePass.ShouldBe("dirty");
    }

    // ------------------------------------------------------------------- gotcha 26: a run-backed pass says its commit

    [Fact]
    public void a_run_backed_pass_still_carries_the_commit_its_exec_run_recorded()
    {
        // weasel-gate: decided by Bobcat runs, which stamp no commit, so nothing said the tree was 33 commits behind master.
        var core = exec("core", Noon.AddMinutes(-10));
        var http = exec("http", Noon.AddMinutes(-10));
        var runs = new[]
        {
            bobcat(RunTag.ForStep("train", "jfx-gate", "core"), Noon.AddMinutes(-9)),
            bobcat(RunTag.ForStep("train", "jfx-gate", "http"), Noon.AddMinutes(-9))
        };

        var done = node(derive([evidence("jfx-gate", core, http)], runs: runs), "jfx-gate");
        done.Status.ShouldBe("done");
        done.Evidence.ShouldBe("run");
        done.Proof.ShouldBe(new GateProofView(Commit, false));

        // So the runner's measure reaches it, and it goes stale like any other pass behind.
        node(derive([evidence("jfx-gate", core, http)], [Behind], runs: runs), "jfx-gate").Status.ShouldBe("stale");

        // The same for a gate with no steps decided by a run under its own tag.
        var whole = node(derive([evidence("whole-gate", exec(null, Noon.AddMinutes(-10)))],
            runs: [bobcat(RunTag.For("train", "whole-gate"), Noon.AddMinutes(-9))]), "whole-gate");
        whole.Evidence.ShouldBe("run");
        whole.Proof.ShouldBe(new GateProofView(Commit, false));
        whole.ProvenAt.ShouldBe(Commit);
    }

    [Fact]
    public void a_bobcat_run_no_exec_run_launched_never_claims_a_commit()
    {
        // Unknown is not stale: nothing names the tree, so nothing is measured and nothing re-arms.
        var gate = node(derive([new GateEvidence { Id = GateEvidence.KeyFor("train", "whole-gate") }], [Behind with { Node = "whole-gate" }],
            runs: [bobcat(RunTag.For("train", "whole-gate"), Noon.AddMinutes(-9))]), "whole-gate");

        gate.Status.ShouldBe("done");
        gate.Proof.ShouldBeNull();
    }

    // ------------------------------------------------------------------- stoat#257: re-verify resets each step

    private static Func<PlanDocument, PlanDocument> asked(DateTimeOffset at)
        => x => x with { ReverifyRequested = new Dictionary<string, AgentApproval> { ["jfx-gate"] = new("Jeremy D. Miller", at) } };

    [Fact]
    public void a_reverified_gates_steps_never_read_passed_from_before_the_request()
    {
        var gate = node(derive(document: asked(Noon)), "jfx-gate");

        gate.Status.ShouldBe("stale");
        gate.Ready.ShouldBeTrue();
        gate.Steps!.Select(x => x.State).ShouldBe(["pending", "pending"]);
        gate.Detail.ShouldBe("stale — Jeremy D. Miller asked for it to be verified again; not run since: core, http");
        // What it proved before stays, which is what the runner re-arms it from.
        gate.ProvenAt.ShouldBe(Commit);

        // One step run again: it alone passes, and the gate is still stale.
        var partly = node(derive([evidence("jfx-gate", exec("core", Noon.AddMinutes(5)), exec("http", Noon.AddMinutes(-10)))], document: asked(Noon)), "jfx-gate");
        partly.Status.ShouldBe("stale");
        partly.Steps!.Select(x => x.State).ShouldBe(["passed", "pending"]);
        partly.Detail!.ShouldEndWith("not run since: http");

        // Both: done again.
        node(derive([evidence("jfx-gate", exec("core", Noon.AddMinutes(5)), exec("http", Noon.AddMinutes(6)))], document: asked(Noon)), "jfx-gate")
            .Status.ShouldBe("done");
    }

    [Fact]
    public void a_run_that_started_before_the_request_never_counts_for_it_even_if_it_finished_after()
    {
        var straddling = evidence("jfx-gate", exec("core", Noon.AddMinutes(-1)), exec("http", Noon.AddMinutes(5)));

        node(derive([straddling], document: asked(Noon)), "jfx-gate").Steps!.Select(x => x.State).ShouldBe(["pending", "passed"]);
    }

    [Fact]
    public void a_reverified_steps_bobcat_run_from_before_the_request_is_history_too()
    {
        var gate = node(derive([new GateEvidence { Id = GateEvidence.KeyFor("train", "jfx-gate") }], document: asked(Noon),
            runs:
            [
                bobcat(RunTag.ForStep("train", "jfx-gate", "core"), Noon.AddMinutes(-9)),
                bobcat(RunTag.ForStep("train", "jfx-gate", "http"), Noon.AddMinutes(-9))
            ]), "jfx-gate");

        gate.Status.ShouldBe("stale");
        gate.Steps!.Select(x => x.State).ShouldBe(["pending", "pending"]);
    }

    [Fact]
    public void a_red_step_after_the_request_fails_the_gate_rather_than_reading_stale()
    {
        var red = evidence("jfx-gate", exec("core", Noon.AddMinutes(5), exitCode: 1), exec("http", Noon.AddMinutes(-10)));

        node(derive([red], document: asked(Noon)), "jfx-gate").Status.ShouldBe("failed");
    }

    [Fact]
    public void a_reverified_gate_worker_is_told_which_steps_are_unproven()
    {
        // gotcha 18: the worker read every step as passed, ran nothing, and exited; twice, and the runner gave up.
        var partly = node(derive([evidence("jfx-gate", exec("core", Noon.AddMinutes(5)), exec("http", Noon.AddMinutes(-10)))], document: asked(Noon)), "jfx-gate");
        var prompt = RunPlanCommand.GateSteps(partly.Steps!.Select(x => new RunnerStep(x.Id, x.Title, x.Run, x.State)).ToList());

        prompt.ShouldContain("- core: already passed");
        prompt.ShouldContain("- http: stoat gate exec --step http -- dotnet test http");
        prompt.ShouldContain("Not proven yet, so run it even if an earlier attempt passed it: http.");

        var stale = node(derive([passed(dirty: true)]), "jfx-gate");
        RunPlanCommand.GateSteps(stale.Steps!.Select(x => new RunnerStep(x.Id, x.Title, x.Run, x.State)).ToList())
            .ShouldContain("Not proven yet, so run each even if an earlier attempt passed it: core (its pass is stale), http (its pass is stale).");
    }

    [Fact]
    public void a_gate_whose_steps_all_passed_tells_its_worker_nothing_is_unproven()
    {
        RunPlanCommand.GateSteps([new RunnerStep("core", null, "dotnet test core", "passed")]).ShouldNotContain("Not proven yet");
    }
}
