using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;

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

    // ------------------------------------------------------------------- a stalled fix

    // ------------------------------------------------------------------- merge races

    // ------------------------------------------------------------------- the failing test, named

}
