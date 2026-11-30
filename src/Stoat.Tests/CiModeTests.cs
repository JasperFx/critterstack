using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;
using Wolverine;

namespace Stoat.Tests;

/// <summary>stoat#224: CI off on purpose, per repository. Nothing waits for checks, and only a card a person put on merge-on-green merges without them.</summary>
public class CiModeTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("ci-mode");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private static readonly CiOffView Off = new("Actions queue; CI gates the release only", "jeremy", DateTimeOffset.UtcNow,
        "CommitGate", "./build.sh CommitGate", "src/Http → dotnet test src/Http/Wolverine.Http.Tests");

    private static RunnerNode openPr(string merge, CiOffView? ciOff, string? mergeable = "mergeable") => new(
        "fix", "issue", "pr-open", false, null, Repo: "JasperFx/wolverine", Merge: merge, Ref: "JasperFx/wolverine#5069", OpenPrNumbers: [5370],
        Prs: [new PullRequestView(5370, "https://github.com/JasperFx/wolverine/pull/5370", "open", null, null, [], null, mergeable, "clean", "abc1234", null, "main")],
        CiOff: ciOff);

    [Fact]
    public void a_merge_on_green_card_merges_without_checks_while_ci_is_off()
    {
        var step = MergeOnGreen.Decide(openPr(MergeOnGreen.Policy, Off))!;

        step.Action.ShouldBe(MergeAction.Merge);
        step.Why.ShouldContain("CI is off on purpose, set by jeremy");
    }

    [Fact]
    public void a_manual_review_card_is_never_merged_because_ci_is_off()
    {
        MergeOnGreen.Decide(openPr("manual-review", Off)).ShouldBeNull();
    }

    [Fact]
    public void ci_off_never_merges_a_pr_that_conflicts()
    {
        MergeOnGreen.Decide(openPr(MergeOnGreen.Policy, Off, mergeable: "conflicting"))!.Action.ShouldBe(MergeAction.Hold);
    }

    [Fact]
    public void with_ci_on_a_merge_on_green_card_still_waits_for_checks()
    {
        MergeOnGreen.Decide(openPr(MergeOnGreen.Policy, null))!.Action.ShouldNotBe(MergeAction.Merge);
    }

    [Fact]
    public void a_worker_in_a_repository_with_ci_off_is_never_told_to_wait_for_checks()
    {
        var node = openPr("manual-review", Off) with { Status = "open", Prs = null, OpenPrNumbers = null };

        var text = RunPlanCommand.issuePrompt("p", new SpawnAgent("fix", 1), node, "/w", "b");

        text.ShouldNotContain("--watch");
        text.ShouldContain("CI is OFF on purpose in this repository (Actions queue; CI gates the release only)");
        text.ShouldContain("`./build.sh CommitGate` (CommitGate). Run only the part of it your change needs");
        text.ShouldContain("src/Http → dotnet test src/Http/Wolverine.Http.Tests");
        text.ShouldContain("A person reviews and merges");
    }

    [Fact]
    public void with_ci_on_the_worker_still_watches_its_checks()
    {
        var node = openPr("manual-review", null) with { Status = "open", Prs = null, OpenPrNumbers = null };

        RunPlanCommand.issuePrompt("p", new SpawnAgent("fix", 1), node, "/w", "b").ShouldContain("gh pr checks <n> --watch");
    }

    [Fact]
    public async Task turning_ci_off_reaches_the_repositorys_cards_and_runner_row_and_back_on_clears_them()
    {
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new RegisterRepository("JasperFx/wolverine", null, null, "agent"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new DeclareRepositoryGate("JasperFx/wolverine", "CommitGate", "./build.sh CommitGate", null, null,
            "agent", "commit", Scope: "src/Http → dotnet test src/Http/Wolverine.Http.Tests"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("p", """
            schema: 1
            plan: p
            repos:
              wv: JasperFx/wolverine
            nodes:
              - id: fix
                kind: issue
                repo: wv
                issue: 5069
            """, "seed"), ct)).Succeeded.ShouldBeTrue();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", true, "Actions queue", "jeremy"), ct)).EventsAppended.ShouldBe(1);
        var status = PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"];

        var off = status.Nodes.Single().CiOff!;
        off.Reason.ShouldBe("Actions queue");
        off.GateCommand.ShouldBe("./build.sh CommitGate");
        off.Scope.ShouldBe("src/Http → dotnet test src/Http/Wolverine.Http.Tests");
        status.Runners!.Single(x => x.Repository == "JasperFx/wolverine").CiOff.ShouldNotBeNull();

        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", true, "Actions queue", "jeremy"), ct)).EventsAppended.ShouldBe(0);
        (await _host.Bus.InvokeAsync<RepositoryCommandResult>(new SetRepositoryCiMode("JasperFx/wolverine", false, null, "jeremy"), ct)).EventsAppended.ShouldBe(1);
        PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), await _host.Reader.LoadAsync(ct))["p"].Nodes.Single().CiOff.ShouldBeNull();
    }

    [Fact]
    public void an_agent_that_is_not_the_plans_live_lead_can_never_turn_ci_off()
    {
        // A person's control: an agent able to turn CI off could have a merge-on-green PR merged with nothing run. Its only MCP twin
        // is the plan's live lead relaying a person's word (stoat#244).
        RelayedControls.OnlyTheLeadRelays(x => (x.StartsWith("set_") && x.EndsWith("_ci")) || x.Contains("ci_mode") || x.Contains("ci_off") || x.Contains("disable_ci"))
            .ShouldBe(["set_repository_ci"]);
    }
}
