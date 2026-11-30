using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;
using Wolverine;

namespace Stoat.Tests;

/// <summary>
/// stoat#268 (design #248 case 1.4, decision 5): with CI off, a head that resolved a conflict is never merged on green until the repository's
/// commit gate passed on it. weasel#802: a web-editor merge dropped a line and only the gate caught it.
/// </summary>
public class ConflictResolutionTests
{
    private const string Conflicted = "aaaaaaa1111111";
    private const string Resolution = "1a2b3c4d5e6f70";
    private static readonly DateTimeOffset At = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

    private static GitHubObservation pr(string head, string? mergeable)
        => new("JasperFx/weasel#802", "pr", "open", "TFMs", [], [], [], false, At, Mergeable: mergeable, HeadSha: head, Base: "main");

    private static GitHubObservation issue(string head, string? mergeable)
        => new("JasperFx/weasel#790", "issue", "open", "TFMs", [], [], [new ClosingPr(802, "open", false, Mergeable: mergeable, HeadSha: head, Base: "main")], false, At);

    [Fact]
    public void a_head_pushed_while_the_pr_conflicts_is_a_resolution_and_survives_github_recomputing()
    {
        // GitHub answers UNKNOWN for the new head while it recomputes: the kept "conflicting" is the old head's, and the push still resolved it.
        var resolved = pr(Resolution, null).KeepingKnownFacts(pr(Conflicted, "conflicting"));
        resolved.ResolvedAt.ShouldBe(Resolution);

        var settled = pr(Resolution, "mergeable").KeepingKnownFacts(resolved);
        settled.ResolvedAt.ShouldBe(Resolution);
        settled.SameAs(resolved).ShouldBeFalse(); // mergeability moved, as it always was news
        pr(Resolution, "mergeable").KeepingKnownFacts(settled).SameAs(settled).ShouldBeTrue();

        issue(Resolution, "mergeable").KeepingKnownFacts(issue(Conflicted, "conflicting")).ClosingPrs.Single().ResolvedAt.ShouldBe(Resolution);
    }

    [Fact]
    public void a_push_to_a_pr_that_did_not_conflict_is_never_a_resolution()
    {
        pr(Resolution, "mergeable").KeepingKnownFacts(pr(Conflicted, "mergeable")).ResolvedAt.ShouldBeNull();
        pr(Conflicted, "conflicting").KeepingKnownFacts(pr(Conflicted, "conflicting")).ResolvedAt.ShouldBeNull();
        issue(Resolution, "mergeable").KeepingKnownFacts(issue(Conflicted, null)).ClosingPrs.Single().ResolvedAt.ShouldBeNull();
    }

    [Fact]
    public void a_later_push_keeps_the_resolution_since_it_is_still_in_the_history()
    {
        var resolved = pr(Resolution, "mergeable").KeepingKnownFacts(pr(Conflicted, "conflicting"));

        pr("ffffffffffffff", "mergeable").KeepingKnownFacts(resolved).ResolvedAt.ShouldBe(Resolution);
    }

    private static readonly CiOffView Off = new("Actions queue", "jeremy", At, "CommitGate", "./build.sh CommitGate", "src/Http → dotnet test src/Http/Http.Tests");

    private static PullRequestView view(string? resolvedAt, bool untested, string checks = "success")
        => new(802, PullRequestView.UrlFor("JasperFx/weasel", 802), "open", checks, null, [], null, "mergeable", "clean", Resolution, null, "main",
            ResolvedAt: resolvedAt, ResolvedUntested: untested);

    private static RunnerNode node(PullRequestView pr, CiOffView? ciOff, IReadOnlyList<LocalGateView>? gates = null) => new(
        "tfm", "issue", "pr-open", false, null, Repo: "JasperFx/weasel", Merge: MergeOnGreen.Policy, Ref: "JasperFx/weasel#790", OpenPrNumbers: [802],
        Checks: pr.Checks, Prs: [pr], CiOff: ciOff, LocalGates: gates);

    [Fact]
    public void a_conflict_resolution_is_never_merged_on_green_untested_with_ci_off()
    {
        var gate = new LocalGateView("CommitGate", "./build.sh CommitGate", RepositoryGateRoles.Commit, false, false, LocalGateStates.NotRun,
            "stoat gate run p/tfm --step CommitGate");

        var step = MergeOnGreen.Decide(node(view(Resolution, untested: true), Off, [gate]))!;

        step.Action.ShouldBe(MergeAction.Hold);
        step.Why.ShouldContain("JasperFx/weasel#802 was resolved at 1a2b3c4, not tested");
        step.Why.ShouldContain("stoat gate run p/tfm --step CommitGate");
        step.Blocked.ShouldBeNull(); // nothing to rebase: the branch merges, it is just not tested

        MergeOnGreen.Decide(node(view(Resolution, untested: true), Off, [gate with { State = LocalGateStates.Running }]))!.Action.ShouldBe(MergeAction.Wait);
        MergeOnGreen.Decide(node(view(Resolution, untested: true), Off with { Gate = null, GateCommand = null }))!.Why.ShouldContain("a person merges it");
    }

    [Fact]
    public void a_conflict_resolution_with_ci_on_still_merges_on_its_green_checks()
    {
        // ResolvedUntested is never stamped with CI on, and even a stale one changes nothing there: CI ran on the head.
        MergeOnGreen.Decide(node(view(Resolution, untested: true), null))!.Action.ShouldBe(MergeAction.Merge);
        MergeOnGreen.Decide(node(view(Resolution, untested: true, checks: "failure"), null))!.Action.ShouldBe(MergeAction.Hold);
        view(Resolution, untested: false).WithResolutionTested(null, _ => false).ResolvedUntested.ShouldBeFalse();
    }

    [Fact]
    public void a_resolution_needs_a_clean_pass_on_its_own_head()
    {
        GateEvidence ran(string commit, bool dirty = false, int exit = 0, string command = "dotnet test src/Http/Http.Tests")
        {
            var evidence = new GateEvidence { Id = "gate/p/tfm" };
            evidence.Runs["CommitGate"] = new GateRun(Guid.NewGuid(), "CommitGate", command, commit, dirty, "box", At, At.AddMinutes(4), exit);
            return evidence;
        }

        LocalGates.PassedOn("CommitGate", ran(Resolution), Resolution).ShouldBeTrue(); // scoped: another command than declared
        LocalGates.PassedOn("CommitGate", ran(Conflicted), Resolution).ShouldBeFalse();
        LocalGates.PassedOn("CommitGate", ran(Resolution, dirty: true), Resolution).ShouldBeFalse();
        LocalGates.PassedOn("CommitGate", ran(Resolution, exit: 1), Resolution).ShouldBeFalse();
        LocalGates.PassedOn(null, ran(Resolution), Resolution).ShouldBeFalse();
    }
}

/// <summary>stoat#268 through the store: the sweep's transition, the gate's evidence and the derived status merge-on-green reads.</summary>
public class ConflictResolutionStatusTests : IAsyncLifetime
{
    private const string Conflicted = "aaaaaaa1111111";
    private const string Resolution = "1a2b3c4d5e6f70";
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("conflict-resolution");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Plan = """
        schema: 1
        plan: weasel-tfm
        repos:
          wz: JasperFx/weasel
        nodes:
          - id: tfm
            kind: issue
            repo: wz
            issue: 790
            merge: merge-on-green
        """;

    private Task<bool> observe(string head, string? mergeable)
        => _host.Recorder.RecordAsync(new GitHubObservation("JasperFx/weasel#790", "issue", "open", "TFMs", [], [],
            [new ClosingPr(802, "open", false, Mergeable: mergeable, HeadSha: head, Base: "main")], false, DateTimeOffset.UtcNow), ct);

    private async Task<RunnerNode> runnerNode()
    {
        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["weasel-tfm"];
        var view = status.Nodes.Single(x => x.Id == "tfm");

        // Through the wire, as the runner reads it.
        var prs = JsonSerializer.Deserialize<List<PullRequestView>>(JsonSerializer.Serialize(view.Prs, JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
        return new RunnerNode("tfm", "issue", view.Status, view.Ready, null, Repo: "JasperFx/weasel", Merge: view.Merge, Ref: "JasperFx/weasel#790",
            OpenPrNumbers: view.OpenPrs, Checks: view.Checks, Prs: prs, CiOff: view.CiOff, LocalGates: view.LocalGates);
    }

    private async Task seed(bool ciOff)
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/weasel", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate("JasperFx/weasel", "CommitGate", "./build.sh CommitGate", null, null,
            "agent", RepositoryGateRoles.Commit, Scope: "src/Http → dotnet test src/Http/Http.Tests"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("weasel-tfm", Plan, "jeremy"), ct)).Succeeded.ShouldBeTrue();
        if (ciOff)
            (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/weasel", true, "Actions queue", "jeremy"), ct)).Succeeded.ShouldBeTrue();

        await observe(Conflicted, "conflicting");
        await observe(Resolution, "mergeable");
    }

    private async Task gatePasses(string commit, string command)
    {
        var run = Guid.NewGuid();
        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunStarted("weasel-tfm", "tfm", run, "CommitGate", command, commit, false, "box"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<GateCommandResult>(new RecordGateRunFinished("weasel-tfm", "tfm", run, 0), ct)).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task a_resolution_with_a_passing_scoped_gate_merges_on_green_with_ci_off()
    {
        await seed(ciOff: true);

        var before = await runnerNode();
        var pr = before.Prs!.Single();
        pr.ResolvedAt.ShouldBe(Resolution);
        pr.ResolvedUntested.ShouldBeTrue();
        pr.Untested.ShouldBe("resolved at 1a2b3c4, not tested");
        MergeOnGreen.Decide(before)!.Action.ShouldBe(MergeAction.Hold);

        // A pass on the conflicted head proves nothing about the resolution.
        await gatePasses(Conflicted, "./build.sh CommitGate");
        MergeOnGreen.Decide(await runnerNode())!.Action.ShouldBe(MergeAction.Hold);

        // A scoped run, not the declared command, on the resolution's head.
        await gatePasses(Resolution, "dotnet test src/Http/Http.Tests");
        var after = await runnerNode();
        after.Prs!.Single().ResolvedUntested.ShouldBeFalse();
        var step = MergeOnGreen.Decide(after)!;
        step.Action.ShouldBe(MergeAction.Merge);
        step.HeadSha.ShouldBe(Resolution);
    }

    [Fact]
    public async Task with_ci_on_a_resolution_is_never_marked_untested_and_merges_on_its_checks()
    {
        await seed(ciOff: false);

        var node = await runnerNode();
        node.Prs!.Single().ResolvedAt.ShouldBe(Resolution);
        node.Prs!.Single().ResolvedUntested.ShouldBeFalse();
        MergeOnGreen.Decide(node with { Checks = "success" })!.Action.ShouldBe(MergeAction.Merge);
    }
}
