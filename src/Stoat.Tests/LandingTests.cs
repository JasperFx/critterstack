using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#261 (design #248 case 1.5): an issue node that reads done while a PR closing it is still open is landing. Its card reads done; its
/// dependents read it as not done until the PR merges or a person closes it (gotcha 24), and merge-on-green still lands its PR (gotcha 11).
/// </summary>
public class LandingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static string document(string merge = "manual-review") =>
        $"""
        schema: 1
        plan: weasel
        repos:
          weasel: JasperFx/weasel
        nodes:
          - id: weasel-tfm
            kind: issue
            repo: weasel
            issue: 789
            merge: {merge}
          - id: weasel-deps
            kind: issue
            repo: weasel
            issue: 791
            depends_on: [weasel-tfm]
          - id: weasel-gate
            kind: test-run-gate
            depends_on: [weasel-deps]
        """;

    private static RegisteredPlan plan(string yaml)
    {
        var parsed = PlanParser.Parse(yaml);
        parsed.Errors.ShouldBeEmpty();
        return new RegisteredPlan(parsed.Document!.Plan, PlanSource.Store, parsed.Document!, null, Now, []);
    }

    /// <summary>weasel#789 closed by hand while weasel#790, which closes it, is still in the state given.</summary>
    private static Dictionary<string, NodeStatusView> status(string prState = "open", bool merged = false, string merge = "manual-review")
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(new GitHubObservation("JasperFx/weasel#789", "issue", "closed", "Move to net10/net11", [], [],
            [new ClosingPr(790, prState, merged, "success", Mergeable: "mergeable", Base: "master")], false, Now));
        gitHub.Upsert(new GitHubObservation("JasperFx/weasel#791", "issue", "open", "Dependencies", [], [], [], false, Now));

        var stores = ObservationStores.Empty() with { GitHub = gitHub };
        return PlanStatus.ForAll(new PlanRegistry([plan(document(merge))]), stores)["weasel"].Nodes.ToDictionary(x => x.Id);
    }

    private static RunnerNode runnerNode(NodeStatusView view)
        => new(view.Id, view.Kind, view.Status, view.Ready, null, Repo: "JasperFx/weasel", Ref: view.Ref, Merge: view.Merge, Checks: view.Checks,
            OpenPrNumbers: view.OpenPrs, OpenPrs: view.OpenPrs?.Count ?? 0, Prs: view.Prs, Unmet: view.Unmet,
            DependsOn: view.DependsOn);

    [Fact]
    public void a_node_with_an_open_pr_never_counts_as_done_for_its_dependents()
    {
        var nodes = status();
        var tfm = nodes["weasel-tfm"];
        var deps = nodes["weasel-deps"];

        // The card still reads done, and says what is landing.
        tfm.Status.ShouldBe("done");
        tfm.Landing.ShouldBe(new NodeLanding(790));

        // Its dependents do not: not ready, the dependency unmet, and a person's merge named as what they wait on.
        deps.Ready.ShouldBeFalse();
        deps.Unmet.ShouldBe(["weasel-tfm"]);
        deps.Stance.ShouldBe(Stances.Waiting);
        deps.BlockedBy!.Single().ShouldBe(new NodeBlocker("weasel-tfm", "weasel", Stances.You, "your merge", 2));
        nodes["weasel-gate"].BlockedBy!.Single().Id.ShouldBe("weasel-tfm");
        tfm.Stance.ShouldBe(Stances.You);
        tfm.Holds.ShouldBe(2);

        NodeDetails.Readiness(deps, [new NodeNeighbour("weasel", "weasel-tfm", tfm.Title, "issue", "done", false, tfm.Landing)])
            .ShouldBe("waiting on `weasel-tfm` (landing #790)");
        NodeDetails.Readiness(tfm, []).ShouldStartWith("done, landing #790");
    }

    [Fact]
    public void a_landed_pr_releases_the_dependents_and_a_closed_one_does_too()
    {
        foreach (var (state, merged) in new[] { ("merged", true), ("closed", false) })
        {
            var nodes = status(state, merged);
            nodes["weasel-tfm"].Status.ShouldBe("done");
            nodes["weasel-tfm"].Landing.ShouldBeNull();
            nodes["weasel-tfm"].Stance.ShouldBeNull();
            nodes["weasel-deps"].Ready.ShouldBeTrue();
            nodes["weasel-deps"].Unmet.ShouldBeNull();
        }
    }

    [Fact]
    public void a_done_nodes_open_pr_is_never_nobodys()
    {
        // jasperfx#1165, #1167 and #1168 sat green after their nodes read done (gotcha 11).
        var auto = status(merge: "merge-on-green")["weasel-tfm"];
        auto.Status.ShouldBe("done");
        auto.Stance.ShouldBe(Stances.Moving);
        auto.StanceWhy.ShouldBe("landing #790");

        var step = MergeOnGreen.Decide(runnerNode(auto))!;
        step.Action.ShouldBe(MergeAction.Merge);
        step.PullRequest.ShouldBe("JasperFx/weasel#790");

        // Under manual review it is a person's merge, never silence.
        var manual = status()["weasel-tfm"];
        manual.Needs.ShouldContain(NodeNeeds.Merge);
        MergeOnGreen.Decide(runnerNode(manual)).ShouldBeNull();
    }

    [Fact]
    public void a_landing_issue_is_never_integrated_before_its_pr_merges()
    {
        // Asking GitHub for its merge commit now would find none and remember "nothing to carry" for good.
        var config = new RunnerConfig(1, 2, "JasperFx/weasel");

        var landing = status().Values.Select(runnerNode).ToList();
        UpstreamIssues.IsLanding(landing.Single(x => x.Id == "weasel-tfm")).ShouldBeTrue();
        UpstreamIssues.ToIntegrate(landing, config).ShouldBeEmpty();

        var landed = status("merged", true).Values.Select(runnerNode).ToList();
        UpstreamIssues.ToIntegrate(landed, config).Single().Id.ShouldBe("weasel-tfm");
    }
}
