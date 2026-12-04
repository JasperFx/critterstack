using Shouldly;
using CritterStack.Coordination;
using CritterStack.Coordination.GitHub;
using CritterStack.Coordination.Plans;

namespace CritterStack.Tests;

/// <summary>
/// From bobcat#819 on nov-11: <c>bobcat-core-tfm</c> moved Bobcat to net11.0 without touching the
/// workflows, main went red with NETSDK1045 and every later Bobcat PR failed the same checks. The runner said "main is red since 7c438f1"
/// in a terminal and the card that did it read done. Now the card says its merge turned main red, and a person owes a fix until one
/// exists. Each test refuses one wrong answer that attribution could give.
/// </summary>
public class BaseBreakTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    private const string SquashSha = "7c438f1aa0b1c2d3e4f5";

    // The sweep's answer: issue #800, closed by PR #819 (squash merged as 7c438f1), and main red at that commit.
    private static string sweep(string mainSha = SquashSha, string mainState = "FAILURE", string mergeCommit = SquashSha) =>
        $$"""
        {
          "data": {
            "repository": {
              "defaultBranch": { "name": "main", "target": { "oid": "{{mainSha}}", "messageHeadline": "Target net11.0 (#819)",
                "statusCheckRollup": { "state": "{{mainState}}", "contexts": { "nodes": [
                  { "__typename": "CheckRun", "id": "CR_build", "name": "build", "conclusion": "{{(mainState == "FAILURE" ? "FAILURE" : "SUCCESS")}}", "status": "COMPLETED" }
                ] } } } },
              "i800": {
                "__typename": "Issue", "state": "CLOSED", "title": "Target net11.0",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [
                  { "number": 819, "state": "MERGED", "merged": true, "isDraft": false, "mergeable": "UNKNOWN", "baseRefName": "main",
                    "headRefOid": "aaaa819", "mergedAt": "2026-11-11T08:58:00Z", "mergeCommit": { "oid": "{{mergeCommit}}" },
                    "commits": { "nodes": [] } }
                ] }
              },
              "i821": {
                "__typename": "PullRequest", "state": "OPEN", "title": "Aspire testing", "isDraft": false, "merged": false,
                "mergeable": "MERGEABLE", "baseRefName": "main", "headRefOid": "bbbb821", "mergeCommit": { "oid": "test-merge-821" },
                "labels": { "nodes": [] }, "commits": { "nodes": [] }
              }
            }
          }
        }
        """;

    private static RegisteredPlan plan(string? fixBrief = null)
    {
        var yaml = """
            schema: 1
            plan: bobcat-net11
            nodes:
              - id: bobcat-core-tfm
                kind: issue
                repo: JasperFx/bobcat
                issue: 800
              - id: bobcat-aspire-testing
                kind: pr
                repo: JasperFx/bobcat
                pr: 821
            """;
        if (fixBrief is not null)
            yaml += $"""

              - id: bobcat-core-tfm-fix-main
                kind: issue
                repo: JasperFx/bobcat
                brief: |
                  {fixBrief}
            """;

        var parsed = PlanParser.Parse(yaml);
        parsed.Errors.ShouldBeEmpty();
        return new RegisteredPlan(parsed.Document!.Plan, PlanSource.Store, parsed.Document, null, Now, []);
    }

    /// <summary>A sweep that saw main green first, then <paramref name="red"/>: the turn the attribution needs.</summary>
    private static ObservationStores observed(string red, string? before = null)
    {
        var github = new GitHubStatusCache();
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", red, Now)) github.Upsert(observation);

        var counts = new CheckCountsCache();
        if (before is not null) counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", before)!, Now.AddMinutes(-1));
        counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", red)!, Now);
        foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", red)) counts.Record(key, live);

        return ObservationStores.Empty() with { GitHub = github, CheckCounts = counts };
    }

    private static NodeStatusView status(ObservationStores stores, string node = "bobcat-core-tfm", string? fixBrief = null)
        => PlanStatus.For(plan(fixBrief), stores).Nodes.Single(x => x.Id == node);

    private static readonly string Green = sweep(mainSha: "0000aaa", mainState: "SUCCESS");

    [Fact]
    public void a_squash_merge_that_turned_main_red_is_attributed_to_its_node()
    {
        var node = status(observed(sweep(), before: Green));

        node.Status.ShouldBe("done");
        var broke = node.BrokeBase.ShouldNotBeNull();
        broke.ShouldBe(broke with
        {
            Repo = "JasperFx/bobcat", Branch = "main", Commit = SquashSha, Pr = 819, Url = "https://github.com/JasperFx/bobcat/pull/819",
            Since = Now, FixNode = null
        });
        broke.Checks.ShouldBe(["build"]);
        broke.Describe().ShouldBe("merged #819 · main red since 7c438f1 (build)");

        node.Needs.ShouldBe([NodeNeeds.FixBase]);
        node.Stance.ShouldBe(Stances.You);
        node.StanceWhy.ShouldBe("its merge turned the base red");
    }

    [Fact]
    public void a_merge_commit_main_went_red_on_is_attributed_whatever_merge_made_it()
    {
        // A merge commit, rather than a squash: GitHub names it as the PR's mergeCommit all the same.
        var merge = sweep(mainSha: "e1e1e1e1merge", mergeCommit: "e1e1e1e1merge");

        status(observed(merge, before: Green)).BrokeBase!.Commit.ShouldBe("e1e1e1e1merge");
    }

    [Fact]
    public void a_red_main_is_never_attributed_to_a_node_whose_merge_is_not_where_it_went_red()
    {
        // Main turned red at a later commit no node merged: #819 merged green, something after it broke main.
        var node = status(observed(sweep(mainSha: "9f9f9f9someoneelse"), before: Green));

        node.BrokeBase.ShouldBeNull();
        node.Needs.ShouldNotContain(NodeNeeds.FixBase);

        // A prefix is not a match either: exact only.
        status(observed(sweep(mainSha: "7c438f1"), before: Green)).BrokeBase.ShouldBeNull();
    }

    [Fact]
    public void a_red_main_the_sweep_never_saw_turn_is_never_attributed_to_its_latest_merge()
    {
        // critterstack restarted with main already red: the commit it first sees is only the latest, and #819 may be merging on top of a red
        // somebody else caused.
        status(observed(sweep())).BrokeBase.ShouldBeNull();
    }

    [Fact]
    public void an_open_prs_merge_commit_is_never_read_so_its_test_merge_is_never_news()
    {
        var open = GitHubGraph.ParseResponse("JasperFx", "bobcat", sweep(), Now).Single(x => x.Ref == "JasperFx/bobcat#821");

        open.MergeCommit.ShouldBeNull();
        status(observed(sweep(mainSha: "test-merge-821"), before: Green), "bobcat-aspire-testing").BrokeBase.ShouldBeNull();
    }

    [Fact]
    public void a_merge_commit_github_leaves_out_is_never_news()
    {
        var cache = new GitHubStatusCache();
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", sweep(), Now)) cache.Upsert(observation).ShouldBeTrue();

        // The next sweep reads the same facts, then one with mergeCommit null for the merged PR: neither is news.
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", sweep(), Now.AddMinutes(1))) cache.Upsert(observation).ShouldBeFalse();
        var withoutCommit = sweep().Replace($$"""{ "oid": "{{SquashSha}}" }""", "null");
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", withoutCommit, Now.AddMinutes(2))) cache.Upsert(observation).ShouldBeFalse();

        cache.Find("JasperFx/bobcat#800")!.ClosingPrs.Single().MergeCommit.ShouldBe(SquashSha);
    }

    [Fact]
    public void a_green_main_never_leaves_a_fix_base_need()
    {
        var stores = observed(sweep(), before: Green);
        status(stores).Needs.ShouldBe([NodeNeeds.FixBase]);

        stores.CheckCounts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", sweep(mainSha: "fixfixfix", mainState: "SUCCESS"))!, Now.AddMinutes(5));

        var node = status(stores);
        node.BrokeBase.ShouldBeNull();
        node.Needs.ShouldBeEmpty();
    }

    [Fact]
    public void a_fix_node_carrying_the_reds_marker_takes_the_need_away_and_never_the_attribution()
    {
        var marker = BaseBreaks.Marker("JasperFx/bobcat", SquashSha);
        marker.ShouldBe($"critterstack-base-red:JasperFx/bobcat@{SquashSha}");

        var node = status(observed(sweep(), before: Green), fixBrief: $"Install the 11.0 SDK in the workflows. {marker}");

        node.BrokeBase!.FixNode.ShouldBe("bobcat-net11/bobcat-core-tfm-fix-main");
        node.Needs.ShouldBeEmpty();
    }

    [Fact]
    public void a_marker_for_another_red_is_never_this_reds_fix()
    {
        var node = status(observed(sweep(), before: Green), fixBrief: BaseBreaks.Marker("JasperFx/bobcat", "0ld0ld0ld"));

        node.BrokeBase!.FixNode.ShouldBeNull();
        node.Needs.ShouldBe([NodeNeeds.FixBase]);
    }

    [Fact]
    public void the_plans_needs_panel_names_the_merge_and_links_its_pr()
    {
        var status = PlanStatus.For(plan(), observed(sweep(), before: Green));

        var item = status.Needs!.Actions.Single(x => x.Kind == NodeNeeds.FixBase).Items.Single();
        item.Node.ShouldBe("bobcat-core-tfm");
        item.Link.ShouldBe("https://github.com/JasperFx/bobcat/pull/819");
        item.Label.ShouldBe("bobcat-core-tfm: merged #819 · main red since 7c438f1 (build)");
    }

    [Fact]
    public void base_breaks_picks_only_the_node_whose_merge_is_the_red_commit()
    {
        var red = new BaseRedView("main", ["build"], ["NETSDK1045"], SquashSha, "Target net11.0 (#819)", Now, Turned: true);
        PullRequestView merged(int number, string commit) => new(number, PullRequestView.UrlFor("JasperFx/bobcat", number), "merged", "success", null, [],
            null, null, null, null, Now, "main", BaseRed: red, MergeCommit: commit);
        NodeStatusView node(string id, PullRequestView pr) => new(id, "issue", id, "done", false, null, null, null, null, null, null, []) { Prs = [pr] };

        var nodes = new[] { node("broke-it", merged(819, SquashSha)), node("before-it", merged(818, "5e5e5e5")) };

        BaseBreaks.For(red, nodes).Select(x => x.Id).ShouldBe(["broke-it"]);
        BaseBreaks.For(red with { Turned = false }, nodes).ShouldBeEmpty();
    }
}
