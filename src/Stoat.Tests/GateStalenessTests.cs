using System.Diagnostics;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Bobcat;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#124: a verification gate re-arms when the branch it verified moves. The runner decides it against real git
/// (the tree the gate passed on against the integration branch's), and the derivation makes a done gate stale.
/// Each refusal has a test named for it.
/// </summary>
public class GateStalenessTests : IDisposable
{
    private const string Branch = "plan/outbox";
    private static readonly DateTimeOffset Noon = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "stoat-staleness", Guid.NewGuid().ToString("N"));
    private readonly string _repo;
    private readonly string _integration;

    public GateStalenessTests()
    {
        _repo = Path.Combine(_root, "repo");
        _integration = Path.Combine(_root, "repo-outbox-integration");
        Directory.CreateDirectory(_repo);
        git(_repo, "init", "-q", "-b", "main");
        git(_repo, "config", "user.email", "test@example.com");
        git(_repo, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(_repo, "core.txt"), "base\n");
        git(_repo, "add", "-A");
        git(_repo, "commit", "-q", "-m", "base");

        var errors = new List<string>();
        IntegrationBranch.Prepare(_repo, Branch, _integration, errors, out _).ShouldBeTrue(string.Join("; ", errors));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : "";
    }

    /// <summary>A node's worktree off the integration branch, one commit of its own (or none), and its tip.</summary>
    private (string Worktree, string Branch, string Tip) node(string id, string? file)
    {
        var worktree = Path.Combine(_root, $"repo-{id}");
        var branch = $"stoat/outbox/{id}";
        git(_repo, "worktree", "add", "-q", worktree, "-b", branch, Branch);
        if (file is not null)
        {
            File.WriteAllText(Path.Combine(worktree, file), $"{id}\n");
            git(worktree, "add", "-A");
            git(worktree, "commit", "-q", "-m", id);
        }

        return (worktree, branch, git(worktree, "rev-parse", "HEAD"));
    }

    private void land((string Worktree, string Branch, string Tip) node, string id)
        => IntegrationBranch.Integrate(_integration, Branch, node.Worktree, node.Branch, $"Integrate {id}").Landed.ShouldBeTrue();

    private IReadOnlyList<StaleGate> stale(string provenAt, bool reverify = true, string status = "done", string branch = Branch)
        => GateStaleness.For(
            [new RunnerNode("branch-green", "test-run-gate", status, false, null, ProvenAt: provenAt)],
            reverify ? new HashSet<string> { "branch-green" } : new HashSet<string>(),
            branch,
            commit => git(_repo, "rev-parse", "--verify", "--quiet", $"{commit}^{{tree}}") is { Length: > 0 } tree ? tree : null,
            git(_repo, "rev-parse", branch),
            behind(branch));

    /// <summary>The runner's commit count: what <paramref name="branch"/> has that a commit does not, or null for a commit not here.</summary>
    private Func<string, int?> behind(string branch)
        => commit => int.TryParse(git(_repo, "rev-list", "--count", $"{commit}..{branch}"), out var count) ? count : null;

    /// <summary>One commit straight onto a branch of the main checkout, as a merged PR would put it there.</summary>
    private string commitOn(string branch, string file)
    {
        git(_repo, "checkout", "-q", branch);
        File.WriteAllText(Path.Combine(_repo, file), $"{file}\n");
        git(_repo, "add", "-A");
        git(_repo, "commit", "-q", "-m", file);
        return git(_repo, "rev-parse", "HEAD");
    }

    // ------------------------------------------------------------------- the runner's decision, against real git

    [Fact]
    public void a_gate_never_re_arms_on_a_branch_move_that_came_from_its_own_landing()
    {
        var gate = node("branch-green", "gate.txt");
        land(gate, "branch-green");

        stale(gate.Tip).ShouldBeEmpty();
    }

    [Fact]
    public void a_verification_gate_that_committed_nothing_is_not_stale_until_something_else_lands()
    {
        var provenAt = git(_repo, "rev-parse", Branch);
        stale(provenAt).ShouldBeEmpty();

        land(node("marten", "marten.txt"), "marten");

        var moved = stale(provenAt).ShouldHaveSingleItem();
        moved.Node.ShouldBe("branch-green");
        moved.ProvenAt.ShouldBe(provenAt);
        moved.Head.ShouldBe(git(_repo, "rev-parse", Branch));
    }

    [Fact]
    public void work_that_landed_after_the_gate_passed_makes_it_stale()
    {
        var gate = node("branch-green", "gate.txt");
        land(gate, "branch-green");
        land(node("review-fix", "fix.txt"), "review-fix");

        stale(gate.Tip).ShouldHaveSingleItem().Node.ShouldBe("branch-green");
    }

    [Fact]
    public void work_that_landed_before_the_gate_did_is_work_it_never_saw()
    {
        // Rebased onto a branch that moved meanwhile: the landed tree is not the one it passed on.
        var gate = node("branch-green", "gate.txt");
        land(node("marten", "marten.txt"), "marten");
        land(gate, "branch-green");

        stale(gate.Tip).ShouldHaveSingleItem();
    }

    [Fact]
    public void a_gate_without_reverify_never_changes_behaviour()
    {
        var provenAt = git(_repo, "rev-parse", Branch);
        land(node("marten", "marten.txt"), "marten");

        stale(provenAt, reverify: false).ShouldBeEmpty();
    }

    [Fact]
    public void unknown_is_not_stale()
    {
        land(node("marten", "marten.txt"), "marten");

        // A commit this checkout does not have, and a gate that is not done, are never reported.
        stale("0123456789abcdef0123456789abcdef01234567").ShouldBeEmpty();
        stale(git(_repo, "rev-parse", "main"), status: "waiting").ShouldBeEmpty();
    }

    // ------------------------------------------------------------------- stoat#228: no integration branch, the release branch

    [Fact]
    public void with_no_integration_branch_a_re_verifying_gate_re_arms_when_its_release_branch_moves()
    {
        // A plan with no `branch:` releases from the default branch: the gate proved main's tip, then a PR merged.
        var provenAt = git(_repo, "rev-parse", "main");
        stale(provenAt, branch: "main").ShouldBeEmpty();

        var merged = commitOn("main", "merged.txt");

        var moved = stale(provenAt, branch: "main").ShouldHaveSingleItem();
        moved.ProvenAt.ShouldBe(provenAt);
        moved.Head.ShouldBe(merged);
    }

    [Fact]
    public void a_gate_never_re_arms_on_its_own_unmerged_commit_while_its_release_branch_stands_still()
    {
        // The gate's agent committed a fix on its own branch: a tree main does not have, and nothing on main it lacks.
        var gate = node("branch-green", "fix.txt");

        stale(gate.Tip, branch: "main").ShouldBeEmpty();
    }

    [Fact]
    public void the_runner_measures_how_far_the_release_branch_moved_past_a_gates_proof_dirty_or_not()
    {
        var provenAt = git(_repo, "rev-parse", "main");
        commitOn("main", "one.txt");
        commitOn("main", "two.txt");

        // A dirty pass has a proof commit and no ProvenAt; it is measured all the same.
        var proofs = GateProofs.For(
            [
                new RunnerNode("jfx-gate", "test-run-gate", "done", false, null, ProofCommit: provenAt),
                new RunnerNode("elsewhere", "test-run-gate", "done", false, null, ProofCommit: "0123456789abcdef0123456789abcdef01234567"),
                new RunnerNode("not-yet", "test-run-gate", "waiting", false, null, ProofCommit: provenAt)
            ],
            GateProofs.Named("origin/main"), behind("main"));

        proofs.ShouldBe([new GateProofBehind("jfx-gate", provenAt, "main", 2)]);
    }

    // ------------------------------------------------------------------- the derivation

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

    private static IReadOnlyList<NodeStatusView> derive(StaleGate[]? stale = null, AgentApproval? asked = null, GateProofBehind[]? proofs = null,
        bool dirty = false)
    {
        var document = PlanParser.Parse(GatePlan).Document!;
        if (asked is not null) document = document with { ReverifyRequested = new Dictionary<string, AgentApproval> { ["branch-green"] = asked } };

        var stores = ObservationStores.Empty() with
        {
            Runs = observed(),
            Gates = new GateEvidenceCache([passedAt("branch-green", "abc1234def", Noon), passedAt("slice-green", "abc1234def", Noon, dirty)], Noon.AddHours(1)),
            StaleGates = new StaleGateCache((stale ?? []).Select(x => ("outbox", x))),
            GateProofs = new GateProofCache((proofs ?? []).Select(x => ("outbox", x)))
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
    public void a_re_verifying_gate_the_branch_moved_past_is_stale_and_ready_and_holds_its_dependents()
    {
        var nodes = derive([new StaleGate("branch-green", "abc1234def", "def5678abc")]);

        var gate = nodes.Single(x => x.Id == "branch-green");
        gate.Status.ShouldBe("stale");
        gate.Detail.ShouldBe("stale — verified at abc1234, the branch is now at def5678");
        gate.Ready.ShouldBeTrue();
        nodes.Single(x => x.Id == "pr").Ready.ShouldBeFalse();
    }

    [Fact]
    public void a_gate_whose_proof_is_behind_its_release_branch_never_shows_a_bare_check()
    {
        // jfx-gate on nov-5-releases: passed at 96b9202 with uncommitted changes, 22 commits behind main.
        var gate = derive(proofs: [new GateProofBehind("slice-green", "abc1234def", "main", 22)], dirty: true).Single(x => x.Id == "slice-green");

        // A dirty pass is not done at all since stoat#256, and still says what it proved.
        gate.Status.ShouldBe("stale");
        gate.ProvenAt.ShouldBeNull();
        gate.Proof.ShouldBe(new GateProofView("abc1234def", true, "main", 22));
        gate.Proof!.Describe().ShouldBe("proven at abc1234 · dirty · 22 behind main");
        gate.Detail.ShouldStartWith("stale — proven at abc1234 · dirty · 22 behind main: it passed with uncommitted changes in the tree");
    }

    [Fact]
    public void a_gate_says_the_commit_it_proved_before_any_runner_has_measured_it()
    {
        var gate = derive(dirty: true).Single(x => x.Id == "slice-green");

        gate.Proof.ShouldBe(new GateProofView("abc1234def", true));
        gate.Proof!.Describe().ShouldBe("proven at abc1234 · dirty");
    }

    [Fact]
    public void a_measurement_of_another_commit_says_nothing_about_this_proof()
    {
        var gate = derive(proofs: [new GateProofBehind("slice-green", "0000000", "main", 22)]).Single(x => x.Id == "slice-green");

        gate.Proof.ShouldBe(new GateProofView("abc1234def", false));
        gate.Detail!.ShouldNotContain("behind");
        gate.Detail!.ShouldNotContain("moved");
    }

    [Fact]
    public void a_stale_report_about_another_pass_or_a_gate_without_reverify_moves_nothing()
    {
        var nodes = derive([new StaleGate("branch-green", "0000000", "def5678abc"), new StaleGate("slice-green", "abc1234def", "def5678abc")]);

        nodes.Single(x => x.Id == "branch-green").Status.ShouldBe("done");
        nodes.Single(x => x.Id == "slice-green").Status.ShouldBe("done");
    }

    [Fact]
    public void a_person_asking_after_the_last_pass_makes_it_stale_and_a_pass_after_that_is_done_again()
    {
        derive(asked: new AgentApproval("jeremy", Noon.AddMinutes(1))).Single(x => x.Id == "branch-green").Detail
            .ShouldBe("stale — jeremy asked for it to be verified again; its last pass is from before that");

        derive(asked: new AgentApproval("jeremy", Noon.AddMinutes(-1))).Single(x => x.Id == "branch-green").Status.ShouldBe("done");
    }

    // ------------------------------------------------------------------- authoring and the registry

    [Fact]
    public void reverify_is_for_gates_and_has_one_word()
    {
        PlanParser.Parse("schema: 1\nplan: p\nnodes:\n  - id: s\n    kind: slice\n    pattern: command\n    reverify: on-branch-change\n")
            .Errors.ShouldContain(x => x.Contains("'reverify' is for test-run-gate nodes"));
        PlanParser.Parse("schema: 1\nplan: p\nnodes:\n  - id: g\n    kind: test-run-gate\n    reverify: always\n")
            .Errors.ShouldContain(x => x.Contains("reverify 'always' is not one of: on-branch-change"));
    }

    [Fact]
    public void only_a_connected_runner_says_a_gate_is_stale()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(new PlanRunnerRegistration("outbox-1", "outbox", "/code/wolverine", null, "box", 4242, false));
        registry.Report("outbox-1", new PlanRunnerStatus("running", [], [], Stale: [new StaleGate("branch-green", "abc", "def")]));

        // No command stream open: its report is history.
        registry.StaleGates().ShouldBeEmpty();
    }

    [Fact]
    public async Task only_a_connected_runner_says_how_far_a_proof_is_behind()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(new PlanRunnerRegistration("outbox-1", "outbox", "/code/wolverine", null, "box", 4242, false));
        var proof = new GateProofBehind("jfx-gate", "abc", "main", 22);
        registry.Report("outbox-1", new PlanRunnerStatus("running", [], [], Proofs: [proof]));

        registry.GateProofs().ShouldBeEmpty();

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();

        registry.GateProofs().ShouldBe([("outbox", proof)]);
    }

    [Fact]
    public async Task a_connected_runners_stale_gates_reach_the_derivation()
    {
        var registry = new PlanRunnerRegistry();
        registry.Register(new PlanRunnerRegistration("outbox-1", "outbox", "/code/wolverine", null, "box", 4242, false));
        registry.Report("outbox-1", new PlanRunnerStatus("running", [], [], Stale: [new StaleGate("branch-green", "abc", "def")]));

        await using var stream = registry.Stream("outbox-1", null, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).GetAsyncEnumerator();
        (await stream.MoveNextAsync()).ShouldBeTrue();

        registry.StaleGates().ShouldBe([("outbox", new StaleGate("branch-green", "abc", "def"))]);
    }
}
