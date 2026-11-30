using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#143, from bobcat-1-0 on 2026-10-16: two merge-on-green PRs, each green alone, merged into a red main; every PR cut
/// from it went red on the same test, and "its agent is fixing it" meant two agents alive and silent for 25 minutes. Each test
/// refuses one way that story could repeat.
/// </summary>
public class RedMainTests
{
    private const string Response =
        """
        {
          "data": {
            "repository": {
              "defaultBranch": { "name": "main", "target": { "oid": "1a2b3c4d5e", "messageHeadline": "Merge pull request #639",
                "statusCheckRollup": { "state": "FAILURE", "contexts": { "nodes": [
                  { "__typename": "CheckRun", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED", "annotations": { "nodes": [] } },
                  { "__typename": "CheckRun", "name": "test", "conclusion": "FAILURE", "status": "COMPLETED", "annotations": { "nodes": [
                    { "title": "Bobcat.Tests.Retries.count_twice", "message": "Expected 2 but was 1", "annotationLevel": "FAILURE" },
                    { "title": "", "message": "Process completed with exit code 1.", "annotationLevel": "FAILURE" },
                    { "title": "NU1902", "message": "a vulnerability warning", "annotationLevel": "WARNING" }
                  ] } }
                ] } } } },
              "i641": {
                "__typename": "PullRequest", "state": "OPEN", "title": "a PR", "isDraft": false, "merged": false,
                "mergeable": "MERGEABLE", "mergeStateStatus": "UNSTABLE", "baseRefName": "main", "headRefOid": "aaa1111",
                "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "FAILURE", "contexts": {
                  "totalCount": 2, "checkRunCountsByState": [ { "state": "SUCCESS", "count": 1 }, { "state": "FAILURE", "count": 1 } ],
                  "statusContextCountsByState": [],
                  "nodes": [
                    { "__typename": "CheckRun", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED", "annotations": { "nodes": [] } },
                    { "__typename": "CheckRun", "name": "test", "conclusion": "FAILURE", "status": "COMPLETED", "annotations": { "nodes": [
                      { "title": "Bobcat.Tests.Retries.count_twice", "message": "Expected 2 but was 1", "annotationLevel": "FAILURE" }
                    ] } }
                  ] } } } }] }
              }
            }
          }
        }
        """;

    // ------------------------------------------------------------------- the sweep

    [Fact]
    public void the_sweep_asks_for_the_default_branchs_ci_in_the_same_query_and_the_annotations_in_their_own()
    {
        var query = GitHubGraph.BuildQuery("JasperFx", "bobcat", [641]);

        query.ShouldContain("defaultBranch: defaultBranchRef { name target { ... on Commit { oid messageHeadline statusCheckRollup");
        // stoat#169: annotations in the sweep made one repository's query cost 594 points, every minute.
        query.ShouldNotContain("annotations");
        query.ShouldContain("... on CheckRun { id name conclusion status }");
    }

    [Fact]
    public void the_default_branch_is_read_red_with_its_failing_check_and_the_test_its_annotation_names()
    {
        var main = GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", Response).ShouldNotBeNull();

        main.Branch.ShouldBe("main");
        main.Red.ShouldBeTrue();
        main.FailingChecks.ShouldBe(["test"]);
        // Not the runner's exit line, and never a warning: the NU1902s are what the person mistook for the failure.
        main.FailingTests.ShouldBe(["Bobcat.Tests.Retries.count_twice"]);
    }

    [Fact]
    public void a_pr_failing_only_what_fails_on_main_is_red_because_of_main_and_says_since_which_merge()
    {
        var cache = new CheckCountsCache();
        foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", Response)) cache.Record(key, live);
        var at = DateTimeOffset.Parse("2026-10-16T19:00:00Z");
        cache.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", Response)!, at);

        var observation = GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, at).Single();
        var pr = PullRequestView.From("JasperFx/bobcat", 641, observation, cache.LiveFor("JasperFx/bobcat#641"), cache.BaseFor("JasperFx/bobcat"));

        pr.FailingTests.ShouldBe(["Bobcat.Tests.Retries.count_twice"]);
        pr.RedOnBase.ShouldBeTrue();
        pr.BaseRed!.Describe().ShouldBe("main is red since 1a2b3c4 'Merge pull request #639' (Bobcat.Tests.Retries.count_twice)");
    }

    [Fact]
    public void main_red_keeps_the_commit_it_first_went_red_on_and_green_clears_it()
    {
        var cache = new CheckCountsCache();
        var red = GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", Response)!;
        cache.RecordBase(red, DateTimeOffset.UtcNow);
        cache.RecordBase(red with { Sha = "9999999aaa", Headline = "Merge pull request #640" }, DateTimeOffset.UtcNow);

        cache.BaseFor("JasperFx/bobcat")!.Value.Red!.Since.ShouldBe("1a2b3c4d5e");

        cache.RecordBase(red with { State = "success", FailingChecks = [] }, DateTimeOffset.UtcNow);
        cache.BaseFor("JasperFx/bobcat")!.Value.Red.ShouldBeNull();
    }

    [Fact]
    public void a_pr_failing_something_main_does_not_is_its_own_to_fix()
    {
        var pr = view(failing: ["test", "lint"]);

        pr.RedOnBase.ShouldBeFalse();
        view(failing: []).RedOnBase.ShouldBeFalse();
    }

    // ------------------------------------------------------------------- the follow-up

    private static readonly BaseRedView RedMain = new("main", ["test"], ["Retries.count_twice"], "1a2b3c4d5e", "Merge pull request #639",
        DateTimeOffset.Parse("2026-10-16T19:00:00Z"));

    private static PullRequestView view(IReadOnlyList<string>? failing = null, string checks = "failure", BaseRedView? baseRed = null,
        string head = "aaa1111", string mergeState = "unstable")
        => new(641, PullRequestView.UrlFor("JasperFx/bobcat", 641), "open", checks, null, failing ?? ["test"], null, "mergeable", mergeState,
            head, null, "main", [], baseRed ?? RedMain);

    private static RunnerNode issue(PullRequestView pr)
        => new("ui-preview", "issue", "pr-open", false, null, Repo: "JasperFx/bobcat", Ref: "JasperFx/bobcat#600",
            OpenPrs: 1, OpenPrNumbers: [pr.Number], Prs: [pr], Merge: MergeOnGreen.Policy, Checks: pr.Checks);

    private static FollowUpState ours(bool busy = false, bool alive = false, TimeSpan? inHand = null, bool heldForBase = false,
        int used = 0, int? behindBy = null, params string[] resumed)
        => new(true, true, busy, used, resumed.ToHashSet(), alive, inHand, heldForBase, behindBy);

    [Fact]
    public void a_pr_red_because_main_is_red_resumes_no_agent_and_says_it_is_mains()
    {
        var decision = FollowUps.Decide(issue(view()), ours(), 2);

        decision.Resume.ShouldBeNull();
        decision.NeedsPerson.ShouldBeNull();
        decision.BaseRed.ShouldBe(RedMain);
        decision.InHand.ShouldNotBeNull().ShouldContain("main is red since 1a2b3c4");
        decision.InHand.ShouldContain("not #641");
    }

    [Fact]
    public void once_main_is_green_a_pr_held_for_it_is_rebased_so_its_ci_runs_against_the_fix()
    {
        var stillRed = view(baseRed: null) with { BaseRed = null };

        var resume = FollowUps.Decide(issue(stillRed), ours(heldForBase: true), 2).Resume.ShouldNotBeNull();

        resume.Kind.ShouldBe(FollowUpKind.Rebase);
        resume.Problem.ShouldBe("#641 went red with main, which is green again");
        FollowUps.Prompt(resume, "/w", "stoat/p/ui-preview", []).ShouldContain("must be rebased onto main");
    }

    [Fact]
    public void the_runner_says_main_is_red_once_for_every_pr_it_holds()
    {
        var first = issue(view());
        var second = issue(view() with { Number = 642 }) with { Id = "ui-watch" };
        var followUps = new Dictionary<string, FollowUpDecision>
        {
            [first.Id] = FollowUps.Decide(first, ours(), 2),
            [second.Id] = FollowUps.Decide(second, ours(), 2),
        };

        var callouts = RunnerCallouts.For([first, second], new RunnerConfig(2, 2, "JasperFx/bobcat"), [], new Dictionary<string, string>(), null,
            DateTimeOffset.UtcNow, followUps: followUps);

        var red = callouts.Where(x => x.Kind == "main-red").ShouldHaveSingleItem();
        red.Detail.ShouldContain("main is red since 1a2b3c4");
        red.Detail.ShouldContain("#641 ('ui-preview')");
        red.Detail.ShouldContain("#642 ('ui-watch')");
        callouts.ShouldNotContain(x => x.Kind == "fix");
    }

    // ------------------------------------------------------------------- a stalled fix

    [Fact]
    public void an_agent_alive_with_no_push_past_the_threshold_is_stalled_and_restarted_once_then_a_persons()
    {
        var pr = issue(view(baseRed: null) with { BaseRed = null });

        FollowUps.Decide(pr, ours(busy: true, alive: true, inHand: TimeSpan.FromMinutes(10)), 2, TimeSpan.FromMinutes(20))
            .InHand.ShouldNotBeNull().ShouldContain("its agent is fixing it");

        var restart = FollowUps.Decide(pr, ours(busy: true, alive: true, inHand: TimeSpan.FromMinutes(25), used: 1), 2, TimeSpan.FromMinutes(20))
            .Resume.ShouldNotBeNull();
        restart.Restart.ShouldBeTrue();
        restart.Attempt.ShouldBe(1);
        restart.Problem.ShouldContain("25 minutes with no push — stalled on the fix");
        FollowUps.Prompt(restart, "/w", "stoat/p/ui-preview", []).ShouldContain("you were stopped");

        FollowUps.Decide(pr, ours(busy: true, alive: true, inHand: TimeSpan.FromMinutes(25), resumed: "JasperFx/bobcat#641@aaa1111"), 2,
                TimeSpan.FromMinutes(20))
            .NeedsPerson.ShouldNotBeNull().ShouldContain("stalled on the fix, needs a person");
    }

    [Fact]
    public void an_agent_only_settling_after_its_exit_is_never_called_stalled()
    {
        var pr = issue(view(baseRed: null) with { BaseRed = null });

        FollowUps.Decide(pr, ours(busy: true, alive: false, inHand: TimeSpan.FromHours(1)), 2, TimeSpan.FromMinutes(20))
            .Resume.ShouldBeNull();
    }

    [Fact]
    public void an_agent_waiting_on_a_red_main_is_never_called_stalled()
    {
        FollowUps.Decide(issue(view()), ours(busy: true, alive: true, inHand: TimeSpan.FromHours(1)), 2, TimeSpan.FromMinutes(20))
            .Resume.ShouldBeNull();
    }

    // ------------------------------------------------------------------- merge races

    [Fact]
    public void merge_on_green_merges_only_a_head_tested_against_its_bases_tip_or_joins_the_merge_queue()
    {
        MergeRace.Decide(queue: false, behindBy: 0).ShouldBe(MergeRoute.Direct);
        MergeRace.Decide(queue: false, behindBy: 3).ShouldBe(MergeRoute.Behind);
        MergeRace.Decide(queue: true, behindBy: null).ShouldBe(MergeRoute.Queue);
        MergeRace.Decide(queue: null, behindBy: null).ShouldBe(MergeRoute.Unknown);
        MergeRace.Decide(queue: false, behindBy: null, baseKnown: false).ShouldBe(MergeRoute.Direct);
    }

    [Fact]
    public void a_green_pr_never_tested_against_mains_tip_is_handed_back_to_its_agent_to_rebase()
    {
        var green = issue(view(checks: "success", failing: [], baseRed: null) with { BaseRed = null, MergeState = "clean" });

        var resume = FollowUps.Decide(green, ours(behindBy: 2), 2).Resume.ShouldNotBeNull();

        resume.Kind.ShouldBe(FollowUpKind.Rebase);
        resume.Problem.ShouldBe("#641 was never tested against main's latest (2 commits behind)");
    }

    // ------------------------------------------------------------------- the failing test, named

    [Fact]
    public void a_red_pr_names_its_failing_test_when_its_check_does()
    {
        var pr = view(baseRed: null) with { BaseRed = null, FailingTests = ["Retries.count_twice"] };

        FollowUps.ProblemOf(FollowUpKind.FixCi, pr).ShouldBe("CI red on #641 (test: Retries.count_twice)");
    }
}
