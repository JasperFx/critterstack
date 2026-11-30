using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Runner;
using Shouldly;

namespace Stoat.Tests;

/// <summary>
/// stoat#129, #130, #132: an agent's job is not over when its PR opens. The sweep observes each PR's mergeability, review,
/// failing checks and head in one place; the card, the payloads and the runner read that one shape; the runner resumes the
/// agent that opened a red or conflicting PR, once per head and within a bound, and then calls a person.
/// </summary>
public class PullRequestFactsTests
{
    private const string Response =
        """
        {
          "data": {
            "repository": {
              "i90": {
                "__typename": "Issue", "state": "OPEN", "title": "an issue",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [
                  { "number": 585, "state": "OPEN", "merged": false, "isDraft": false,
                    "mergeable": "CONFLICTING", "mergeStateStatus": "DIRTY", "reviewDecision": "REVIEW_REQUIRED",
                    "mergedAt": null, "baseRefName": "main", "headRefOid": "abc1234def",
                    "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "FAILURE", "contexts": {
                      "totalCount": 3,
                      "checkRunCountsByState": [ { "state": "SUCCESS", "count": 1 }, { "state": "FAILURE", "count": 1 } ],
                      "statusContextCountsByState": [ { "state": "ERROR", "count": 1 } ],
                      "nodes": [
                        { "__typename": "CheckRun", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED" },
                        { "__typename": "CheckRun", "name": "test", "conclusion": "FAILURE", "status": "COMPLETED" },
                        { "__typename": "StatusContext", "context": "ci/legacy", "state": "ERROR" }
                      ] } } } }] } },
                  { "number": 584, "state": "MERGED", "merged": true, "isDraft": false,
                    "mergeable": "UNKNOWN", "mergedAt": "2026-10-16T16:28:00Z", "baseRefName": "main", "headRefOid": "fff0000aaa",
                    "commits": { "nodes": [] } }
                ] }
              },
              "i91": {
                "__typename": "PullRequest", "state": "OPEN", "title": "a PR", "isDraft": true, "merged": false,
                "mergeable": "MERGEABLE", "mergeStateStatus": "BEHIND", "reviewDecision": "APPROVED",
                "baseRefName": "main", "headRefOid": "0123456789", "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "SUCCESS", "contexts": {
                  "totalCount": 1, "checkRunCountsByState": [ { "state": "SUCCESS", "count": 1 } ], "statusContextCountsByState": [],
                  "nodes": [ { "__typename": "CheckRun", "name": "build", "conclusion": "SUCCESS", "status": "COMPLETED" } ]
                } } } }] }
              }
            }
          }
        }
        """;

    [Fact]
    public void the_query_asks_for_mergeability_review_head_and_the_checks_by_name()
    {
        var query = GitHubGraph.BuildQuery("JasperFx", "bobcat", [90]);

        query.ShouldContain("fragment PrFacts on PullRequest");
        foreach (var field in new[] { "mergeable", "mergeStateStatus", "reviewDecision", "mergedAt", "baseRefName", "headRefOid" })
            query.ShouldContain(field);
        query.ShouldContain("... on CheckRun { id name conclusion");
        query.ShouldContain("... on StatusContext { context state");
    }

    [Fact]
    public void a_closing_pr_carries_its_settled_facts_and_unknown_mergeability_is_not_an_answer()
    {
        var issue = GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, DateTimeOffset.UtcNow).Single(x => x.Kind == "issue");

        issue.ClosingPrs[0].ShouldBe(new ClosingPr(585, "open", false, "failure", Draft: false, Mergeable: "conflicting",
            Review: "review_required", HeadSha: "abc1234def", MergedAt: null, Base: "main"));
        // GitHub's UNKNOWN means it is still computing, never "mergeable" and never "conflicting".
        issue.ClosingPrs[1].Mergeable.ShouldBeNull();
        issue.ClosingPrs[1].MergedAt.ShouldBe(DateTimeOffset.Parse("2026-10-16T16:28:00Z"));
    }

    [Fact]
    public void a_pr_node_carries_the_same_facts_on_its_own_observation()
    {
        var pr = GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, DateTimeOffset.UtcNow).Single(x => x.Kind == "pr");

        pr.Mergeable.ShouldBe("mergeable");
        pr.Review.ShouldBe("approved");
        pr.HeadSha.ShouldBe("0123456789");
        pr.Draft.ShouldBeTrue();
    }

    [Fact]
    public void what_moves_with_every_check_is_the_sweeps_memory_with_the_failing_checks_named()
    {
        var live = GitHubGraph.ParseLive("JasperFx", "bobcat", Response);

        live["JasperFx/bobcat#585"].FailingChecks.ShouldBe(["test", "ci/legacy"]);
        live["JasperFx/bobcat#585"].MergeState.ShouldBe("dirty");
        live["JasperFx/bobcat#585"].Counts.ShouldBe(new CheckCounts(0, 1, 2, 3));
        live["JasperFx/bobcat#91"].MergeState.ShouldBe("behind");
        live["JasperFx/bobcat#91"].FailingChecks.ShouldBeEmpty();
    }

    [Fact]
    public void github_still_computing_mergeability_is_never_news()
    {
        var at = DateTimeOffset.UtcNow;
        var conflicting = GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, at).Single(x => x.Kind == "issue");
        var computing = conflicting with
        {
            ClosingPrs = conflicting.ClosingPrs.Select(x => x with { Mergeable = null }).ToList()
        };

        var cache = new GitHubStatusCache();
        cache.Upsert(conflicting).ShouldBeTrue();
        cache.Upsert(computing).ShouldBeFalse();
        cache.Find(conflicting.Ref)!.ClosingPrs[0].Mergeable.ShouldBe("conflicting");

        // A real answer is news.
        cache.Upsert(conflicting with { ClosingPrs = conflicting.ClosingPrs.Select(x => x with { Mergeable = "mergeable" }).ToList() })
            .ShouldBeTrue();
    }

    [Fact]
    public void an_issue_cards_status_lists_every_pr_with_its_state_ci_review_and_mergeability()
    {
        var at = DateTimeOffset.UtcNow;
        var cache = new GitHubStatusCache();
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", Response, at)) cache.Upsert(observation);
        var live = new CheckCountsCache();
        foreach (var (pr, facts) in GitHubGraph.ParseLive("JasperFx", "bobcat", Response)) live.Record(pr, facts);

        var parsed = PlanParser.Parse(
            """
            schema: 1
            plan: prs
            repos:
              bobcat: JasperFx/bobcat
            nodes:
              - id: fix
                kind: issue
                repo: bobcat
                issue: 90
              - id: bump
                kind: pr
                repo: bobcat
                pr: 91
            """);
        parsed.Errors.ShouldBeEmpty();
        var plan = new RegisteredPlan("prs", PlanSource.Store, parsed.Document, null, DateTimeOffset.UtcNow, []);

        var view = PlanStatus.For(plan, ObservationStores.Empty() with { GitHub = cache, CheckCounts = live });

        var prs = view.Nodes.Single(x => x.Id == "fix").Prs!;
        prs.Select(x => (x.Number, x.State)).ShouldBe([(585, "open"), (584, "merged")]);
        prs[0].Url.ShouldBe("https://github.com/JasperFx/bobcat/pull/585");
        prs[0].FailingChecks.ShouldBe(["test", "ci/legacy"]);
        prs[0].Conflicts.ShouldBeTrue();
        prs[0].Review.ShouldBe("review_required");
        prs[1].MergedAt.ShouldNotBeNull();

        var own = view.Nodes.Single(x => x.Id == "bump").Prs!.Single();
        own.State.ShouldBe("draft");
        own.Behind.ShouldBeTrue();
    }
}

public class MergeOnGreenConflictTests
{
    private static PullRequestView pr(int number = 586, string? mergeable = "mergeable", string? mergeState = "clean",
        string? checks = "success", string? review = null, string? head = "aaa1111", IReadOnlyList<string>? failing = null)
        => new(number, PullRequestView.UrlFor("JasperFx/bobcat", number), "open", checks, null, failing ?? [], review, mergeable,
            mergeState, head, null, "main");

    private static RunnerNode node(PullRequestView view, string merge = MergeOnGreen.Policy)
        => new("lifecycle-acceptance", "issue", "pr-open", false, null, Repo: "JasperFx/bobcat", Ref: "JasperFx/bobcat#550",
            Merge: merge, Checks: view.Checks, OpenPrNumbers: [view.Number], OpenPrs: 1, Prs: [view]);

    [Fact]
    public void a_conflicting_pr_is_held_before_any_merge_is_attempted_however_green_its_ci()
    {
        // JasperFx/bobcat#586: green CI, CONFLICTING, and the runner called mergePullRequest anyway.
        var step = MergeOnGreen.Decide(node(pr(mergeable: "conflicting", mergeState: "dirty")))!;

        step.Action.ShouldBe(MergeAction.Hold);
        step.Blocked.ShouldBe("conflicts");
        step.Why.ShouldContain("conflicts with main");
    }

    [Fact]
    public void a_branch_behind_a_required_up_to_date_base_is_held_for_a_rebase_too()
    {
        var step = MergeOnGreen.Decide(node(pr(mergeState: "behind")))!;
        step.Action.ShouldBe(MergeAction.Hold);
        step.Blocked.ShouldBe("behind");
    }

    [Fact]
    public void a_required_review_holds_for_a_person_and_is_no_rebase()
    {
        var step = MergeOnGreen.Decide(node(pr(review: "review_required")))!;
        step.Action.ShouldBe(MergeAction.Hold);
        step.Blocked.ShouldBeNull();
    }

    [Fact]
    public void a_merge_carries_the_head_it_was_decided_on_so_a_new_push_re_arms_it()
    {
        MergeOnGreen.Decide(node(pr(head: "aaa1111")))!.HeadSha.ShouldBe("aaa1111");
        MergeOnGreen.Decide(node(pr(head: "bbb2222")))!.HeadSha.ShouldBe("bbb2222");
    }

    [Fact]
    public void only_a_refusal_about_the_branch_itself_clears_on_a_push()
    {
        MergeOnGreen.RefusalClearsOnPush("GraphQL: Pull Request has merge conflicts (mergePullRequest)").ShouldBeTrue();
        MergeOnGreen.RefusalClearsOnPush("GraphQL: Head branch is out of date. Review and try the merge again.").ShouldBeTrue();
        MergeOnGreen.RefusalClearsOnPush("GraphQL: At least 1 approving review is required by reviewers with write access.").ShouldBeFalse();
        MergeOnGreen.RefusalClearsOnPush(null).ShouldBeFalse();
    }
}

public class FollowUpTests
{
    private static PullRequestView pr(string? mergeable = "mergeable", string? mergeState = "clean", string? checks = "success",
        string? head = "abc1234", string state = "open", IReadOnlyList<string>? failing = null)
        => new(585, PullRequestView.UrlFor("JasperFx/bobcat", 585), state, checks, null, failing ?? [], null, mergeable, mergeState,
            head, null, "main");

    private static RunnerNode issue(params PullRequestView[] prs)
        => new("theory-row-identity", "issue", "pr-open", false, null, Repo: "JasperFx/bobcat", Ref: "JasperFx/bobcat#560",
            OpenPrs: prs.Count(x => x.IsOpen), OpenPrNumbers: prs.Where(x => x.IsOpen).Select(x => x.Number).ToList(), Prs: prs);

    private static FollowUpState ours(int used = 0, bool busy = false, bool canResume = true, params string[] resumed)
        => new(LaunchedHere: true, canResume, busy, used, resumed.ToHashSet());

    [Fact]
    public void red_ci_resumes_the_agent_that_opened_the_pr_naming_the_failing_check()
    {
        // JasperFx/bobcat#585: the agent exited at "PR open" and the PR sat red until a person looked.
        var decision = FollowUps.Decide(issue(pr(checks: "failure", failing: ["test"])), ours(), 2);

        decision.Resume.ShouldNotBeNull();
        decision.Resume.Kind.ShouldBe(FollowUpKind.FixCi);
        decision.Resume.Attempt.ShouldBe(1);
        decision.Resume.Problem.ShouldBe("CI red on #585 (test)");
        decision.Resume.Key.ShouldBe("JasperFx/bobcat#585@abc1234");
    }

    [Fact]
    public void a_conflict_is_a_rebase_and_comes_before_red_ci()
    {
        var decision = FollowUps.Decide(issue(pr(mergeable: "conflicting", mergeState: "dirty", checks: "failure")), ours(), 2);

        decision.Resume!.Kind.ShouldBe(FollowUpKind.Rebase);
        decision.Resume.Problem.ShouldBe("#585 conflicts with main");
    }

    [Fact]
    public void a_green_mergeable_pr_needs_nothing()
    {
        FollowUps.Decide(issue(pr()), ours(), 2).ShouldBe(FollowUpDecision.Nothing);
        // CI still running is not red.
        FollowUps.Decide(issue(pr(checks: "pending")), ours(), 2).ShouldBe(FollowUpDecision.Nothing);
    }

    [Fact]
    public void an_agent_is_resumed_once_per_head_and_a_head_it_did_not_move_calls_a_person()
    {
        var red = issue(pr(checks: "failure"));

        var again = FollowUps.Decide(red, ours(used: 1, resumed: "JasperFx/bobcat#585@abc1234"), 2);
        again.Resume.ShouldBeNull();
        again.NeedsPerson!.ShouldContain("pushed nothing new");

        // It pushed, and the new head is red too: that is a second attempt, not the same one.
        FollowUps.Decide(issue(pr(checks: "failure", head: "def5678")), ours(used: 1, resumed: "JasperFx/bobcat#585@abc1234"), 2)
            .Resume!.Attempt.ShouldBe(2);
    }

    [Fact]
    public void the_bound_is_shared_and_a_person_is_called_past_it()
    {
        var decision = FollowUps.Decide(issue(pr(checks: "failure", failing: ["test"])), ours(used: 2), 2);

        decision.Resume.ShouldBeNull();
        decision.NeedsPerson.ShouldBe("CI red on #585 (test) after 2 fix attempts — needs a person");
    }

    [Fact]
    public void an_agent_still_on_it_is_never_resumed_twice()
    {
        var decision = FollowUps.Decide(issue(pr(mergeable: "conflicting")), ours(busy: true), 2);
        decision.Resume.ShouldBeNull();
        decision.NeedsPerson.ShouldBeNull();
        decision.InHand.ShouldBe("#585 conflicts with main — its agent is rebasing");
    }

    [Fact]
    public void a_pr_this_run_did_not_open_is_never_followed_up()
    {
        FollowUps.Decide(issue(pr(checks: "failure")), ours() with { LaunchedHere = false }, 2).ShouldBe(FollowUpDecision.Nothing);
    }

    [Fact]
    public void a_launcher_that_cannot_resume_hands_straight_to_a_person()
    {
        FollowUps.Decide(issue(pr(checks: "failure")), ours(canResume: false), 2).NeedsPerson!.ShouldContain("cannot resume");
    }

    [Fact]
    public void nothing_is_decided_without_a_head_to_spend_the_attempt_on()
    {
        FollowUps.Decide(issue(pr(checks: "failure", head: null)), ours(), 2).ShouldBe(FollowUpDecision.Nothing);
    }

    [Fact]
    public void the_resume_prompt_says_how_to_rebase_without_hand_merging_and_never_to_touch_a_test()
    {
        var rebase = FollowUps.Decide(issue(pr(mergeable: "conflicting")), ours(), 2).Resume!;
        var text = FollowUps.Prompt(rebase, "/code/bobcat-theory-row-identity", "stoat/bobcat-1-0/theory-row-identity", ["#583", "#584"]);

        text.ShouldContain("after #583, #584 merged there");
        text.ShouldContain("git rebase origin/main");
        text.ShouldContain("REGENERATED");
        text.ShouldContain("--force-with-lease");
        text.ShouldContain("ask a person");
        text.ShouldContain("fix attempt 1 of 2");

        var fix = FollowUps.Decide(issue(pr(checks: "failure", failing: ["test"])), ours(), 2).Resume!;
        var fixing = FollowUps.Prompt(fix, "/w", "b", []);
        fixing.ShouldContain("--log-failed");
        fixing.ShouldContain("Never edit, skip or loosen a test");
        fixing.ShouldContain("ONCE");
    }

    [Fact]
    public void a_follow_up_needing_a_person_is_a_fix_callout_and_no_longer_a_review()
    {
        var node = issue(pr(checks: "failure", failing: ["test"])) with { Merge = "manual-review" };
        var config = new RunnerConfig(2, 2, "JasperFx/bobcat");
        var followUps = new Dictionary<string, FollowUpDecision>
        {
            [node.Id] = FollowUps.Decide(node, ours(used: 2), 2)
        };

        var callouts = RunnerCallouts.For([node], config, [], new Dictionary<string, string>(), null, DateTimeOffset.UtcNow,
            followUps: followUps);

        callouts.Single().Kind.ShouldBe("fix");
        callouts.Single().Detail.ShouldContain("needs a person");
    }

    [Fact]
    public void a_pr_its_agent_is_fixing_is_said_as_not_ready_for_review()
    {
        var node = issue(pr(checks: "failure", failing: ["test"]));
        var config = new RunnerConfig(2, 2, "JasperFx/bobcat");
        var followUps = new Dictionary<string, FollowUpDecision> { [node.Id] = FollowUps.Decide(node, ours(busy: true), 2) };

        var review = RunnerCallouts.For([node], config, [], new Dictionary<string, string>(), null, DateTimeOffset.UtcNow,
            followUps: followUps).Single();

        review.Kind.ShouldBe("review");
        review.Detail.ShouldContain("its agent is fixing it; not ready for review yet");
    }
}
