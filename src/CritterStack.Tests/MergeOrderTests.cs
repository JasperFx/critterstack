using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// Under manual review critterstack cannot stop a person merging out of order on GitHub. weasel#792
/// (<c>weasel-deps</c>) merged ahead of weasel#790 (<c>weasel-tfm</c>), which it depends on, and made the TFM move conflict. So the needs list merges
/// upstream first, and a dependent's merge says what it should follow.
/// </summary>
public class MergeOrderTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    // The dependent comes first in the document, so the plan's own order would offer it first.
    private const string Weasel = """
        schema: 1
        plan: weasel
        repos:
          weasel: JasperFx/weasel
        nodes:
          - id: weasel-deps
            kind: issue
            repo: weasel
            issue: 791
            depends_on: [weasel-tfm, jfx/jfx-core]
          - id: weasel-docs
            kind: issue
            repo: weasel
            issue: 795
          - id: weasel-tfm
            kind: issue
            repo: weasel
            issue: 789
            depends_on: [weasel-prep]
          - id: weasel-prep
            kind: issue
            repo: weasel
            issue: 787
        """;

    private const string Jfx = """
        schema: 1
        plan: jfx
        repos:
          jasperfx: JasperFx/jasperfx
        nodes:
          - id: jfx-core
            kind: issue
            repo: jasperfx
            issue: 1160
            depends_on: [jfx-tfm]
          - id: jfx-tfm
            kind: issue
            repo: jasperfx
            issue: 1156
        """;

    private static RegisteredPlan plan(string yaml)
    {
        var parsed = PlanParser.Parse(yaml);
        parsed.Errors.ShouldBeEmpty();
        return new RegisteredPlan(parsed.Document!.Plan, PlanSource.Store, parsed.Document!, null, Now, []);
    }

    private static GitHubObservation issue(string reference, string state, params ClosingPr[] prs)
        => new(reference, "issue", state, reference, [], [], prs, false, Now);

    private static ClosingPr pr(int number, string state = "open", bool merged = false)
        => new(number, state, merged, "success", Mergeable: "mergeable", Base: "main");

    /// <param name="tfmPr">weasel#790's state: open (weasel-tfm reads done and is landing it) or merged.</param>
    /// <param name="jfxTfmPr">jasperfx#1157's state, two hops above weasel-deps through jfx-core, which has no PR yet.</param>
    private static IReadOnlyDictionary<string, PlanStatusView> status(string tfmPr = "open", string jfxTfmPr = "merged")
    {
        var gitHub = new GitHubStatusCache();
        gitHub.Upsert(issue("JasperFx/weasel#789", "closed", pr(790, tfmPr, tfmPr == "merged")));
        gitHub.Upsert(issue("JasperFx/weasel#791", "open", pr(792)));
        gitHub.Upsert(issue("JasperFx/weasel#795", "open", pr(796)));
        gitHub.Upsert(issue("JasperFx/weasel#787", "closed"));
        gitHub.Upsert(issue("JasperFx/jasperfx#1156", jfxTfmPr == "merged" ? "closed" : "open", pr(1157, jfxTfmPr, jfxTfmPr == "merged")));
        gitHub.Upsert(issue("JasperFx/jasperfx#1160", "open"));

        var stores = ObservationStores.Empty() with { GitHub = gitHub };
        return PlanStatus.ForAll(new PlanRegistry([plan(Weasel), plan(Jfx)]), stores);
    }

    private static PlanNeed merges(PlanStatusView plan) => plan.Needs!.Actions.Single(x => x.Kind == NodeNeeds.Merge);

    [Fact]
    public void a_dependents_merge_is_never_offered_ahead_of_its_upstreams_open_pr()
    {
        var weasel = status()["weasel"];
        var merge = merges(weasel);

        // weasel-deps is first in the document; weasel#790 still goes first, and #792 says why it waits.
        merge.Items.Select(x => x.Node).ShouldBe(["weasel-tfm", "weasel-docs", "weasel-deps"]);
        merge.Items.Single(x => x.Node == "weasel-deps").After.ShouldBe("after #790 (weasel-tfm): this depends on it");
        merge.Items.Single(x => x.Node == "weasel-tfm").After.ShouldBeNull();

        // The card, the strip and the table read the same answer off the node.
        var deps = weasel.Nodes.Single(x => x.Id == "weasel-deps");
        deps.MergeOrder!.Rank.ShouldBe(2);
        deps.MergeOrder.After.ShouldBe([new MergeUpstream("weasel-tfm", 790, "https://github.com/JasperFx/weasel/pull/790", "JasperFx/weasel")]);
        weasel.Nodes.Single(x => x.Id == "weasel-tfm").MergeOrder!.Rank.ShouldBeLessThan(deps.MergeOrder.Rank);
    }

    [Fact]
    public void a_merge_naming_no_open_upstream_carries_no_after_line()
    {
        // weasel#790 merged: weasel-tfm is done for its dependents, and nothing above weasel-deps is open.
        var weasel = status(tfmPr: "merged")["weasel"];

        merges(weasel).Items.ShouldAllBe(x => x.After == null);
        weasel.Nodes.Single(x => x.Id == "weasel-deps").MergeOrder!.After.ShouldBeEmpty();
        weasel.Nodes.Single(x => x.Id == "weasel-deps").MergeOrder!.Words.ShouldBeNull();

        // A node owing no merge carries no merge order at all.
        weasel.Nodes.Single(x => x.Id == "weasel-prep").MergeOrder.ShouldBeNull();
    }

    [Fact]
    public void an_open_pr_in_another_plan_two_hops_up_is_named_with_its_repository()
    {
        // jasperfx#1157 is open under jfx-tfm; jfx-core (no PR yet) sits between it and weasel-deps.
        var weasel = status(tfmPr: "merged", jfxTfmPr: "open")["weasel"];

        merges(weasel).Items.Single(x => x.Node == "weasel-deps").After
            .ShouldBe("after JasperFx/jasperfx#1157 (jfx/jfx-tfm): this depends on it");
    }

    [Fact]
    public void a_merge_under_several_open_upstreams_names_every_one()
    {
        var weasel = status(tfmPr: "open", jfxTfmPr: "open")["weasel"];

        merges(weasel).Items.Single(x => x.Node == "weasel-deps").After
            .ShouldBe("after #790 (weasel-tfm) and JasperFx/jasperfx#1157 (jfx/jfx-tfm): this depends on them");
    }

    private static NodeStatusView merging(string id, string? repository, int holds, int pr, params string[] dependsOn)
        => new NodeStatusView(id, "issue", id, "pr-open", false, null, null, null, null, [pr], null, dependsOn)
        {
            Plan = "p",
            Repository = repository,
            Merge = "manual-review",
            Needs = [NodeNeeds.Merge],
            Holds = holds,
            Prs = [new PullRequestView(pr, $"https://github.com/{repository}/pull/{pr}", "open", "success", null, [], null, "mergeable", null, null, null, "main")],
        };

    [Fact]
    public void the_merge_order_is_depth_then_repository_order_then_holds_never_holds_alone()
    {
        // c depends on a and holds the most behind it: by holds alone it would be offered first.
        var views = new Dictionary<string, NodeStatusView>
        {
            ["p/c"] = merging("c", "JasperFx/weasel", 9, 3, "a"),
            ["p/a"] = merging("a", "JasperFx/weasel", 1, 1),
            ["p/b"] = merging("b", "JasperFx/jasperfx", 1, 2),
            ["p/d"] = merging("d", "JasperFx/weasel", 4, 4),
        };
        var deps = views.ToDictionary(x => x.Key, x => x.Value.DependsOn.Select(d => $"p/{d}").ToArray());

        var stamped = MergeOrder.Stamp(views, deps, [("p", ["p/c", "p/a", "p/b", "p/d"], ["JasperFx/jasperfx", "JasperFx/weasel"])]);
        var needs = PlanNeeds.For(new[] { "p/c", "p/a", "p/b", "p/d" }.Select(x => stamped[x]).ToList())!;

        // jasperfx before weasel; within weasel, d holds more than a; c, under a's open PR, last.
        needs.Actions.Single(x => x.Kind == NodeNeeds.Merge).Items.Select(x => x.Node).ShouldBe(["b", "d", "a", "c"]);
        stamped["p/c"].MergeOrder!.Words.ShouldBe("after #1 (a): this depends on it");
    }

    [Fact]
    public void a_merge_is_never_ordered_after_its_own_pr()
    {
        // critterstack#63: wolverine#6160 closes both issues. delete-by-id depends on fixes, and both carry #6160 open: no "after #6160".
        // Above them, an upstream with a PR of its own is still named, walked to through the shared PR.
        var views = new Dictionary<string, NodeStatusView>
        {
            ["p/base"] = merging("base", "JasperFx/wolverine", 0, 6100),
            ["p/fixes"] = merging("fixes", "JasperFx/wolverine", 1, 6160, "base"),
            ["p/delete-by-id"] = merging("delete-by-id", "JasperFx/wolverine", 0, 6160, "fixes"),
        };
        var deps = views.ToDictionary(x => x.Key, x => x.Value.DependsOn.Select(d => $"p/{d}").ToArray());

        var stamped = MergeOrder.Stamp(views, deps, [("p", ["p/base", "p/fixes", "p/delete-by-id"], ["JasperFx/wolverine"])]);

        stamped["p/delete-by-id"].MergeOrder!.Words.ShouldBe("after #6100 (base): this depends on it");
        stamped["p/fixes"].MergeOrder!.Words.ShouldBe("after #6100 (base): this depends on it");
        // One PR never ranks below itself: both of #6160's nodes sit one level under #6100.
        stamped["p/fixes"].MergeOrder!.Rank.ShouldBeLessThan(3);
        stamped["p/delete-by-id"].MergeOrder!.Rank.ShouldBeLessThan(3);
        stamped["p/base"].MergeOrder!.Rank.ShouldBe(0);

        // With nothing else upstream, the shared PR names no "after" at all.
        var alone = new Dictionary<string, NodeStatusView>
        {
            ["p/fixes"] = merging("fixes", "JasperFx/wolverine", 1, 6160),
            ["p/delete-by-id"] = merging("delete-by-id", "JasperFx/wolverine", 0, 6160, "fixes"),
        };
        var aloneDeps = alone.ToDictionary(x => x.Key, x => x.Value.DependsOn.Select(d => $"p/{d}").ToArray());
        var both = MergeOrder.Stamp(alone, aloneDeps, [("p", ["p/fixes", "p/delete-by-id"], ["JasperFx/wolverine"])]);
        both["p/delete-by-id"].MergeOrder!.Words.ShouldBeNull();
        both["p/delete-by-id"].MergeOrder!.After.ShouldBeEmpty();
    }
}
