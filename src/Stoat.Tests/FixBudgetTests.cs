using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;

namespace Stoat.Tests;

/// <summary>
/// stoat#262 (design #248 case 1.1-1.2): a PR's trouble spends a budget by its cause. A conflict another PR's merge made spends rebases, one per PR
/// head and base tip; the agent's own trouble spends its fixes. Both are kept on the node's claim stream, so a runner restart neither resets
/// them nor forgets a PR its agent opened, and a landing node's PR is followed up like one still in <c>pr-open</c>.
/// </summary>
public class FixBudgetTests
{
    private const string Repo = "JasperFx/marten";
    private static readonly DateTimeOffset Opened = DateTimeOffset.Parse("2026-11-12T09:00:00Z");

    private static PullRequestView pr(string head = "aaa1111", string? mergeable = "mergeable", string? mergeState = "clean", string checks = "success",
        int number = 5852, string state = "open", DateTimeOffset? mergedAt = null, string? mergeCommit = null)
        => new(number, PullRequestView.UrlFor(Repo, number), state, checks, null, checks == "failure" ? ["test"] : [], null, mergeable, mergeState, head,
            mergedAt, "main", MergeCommit: mergeCommit);

    private static PullRequestView conflicting(string head = "aaa1111") => pr(head, "conflicting", "dirty");

    private static PullRequestView merged(int number, string commit, int minutesAfter)
        => pr($"h{number}", null, null, number: number, state: "merged", mergedAt: Opened.AddMinutes(minutesAfter), mergeCommit: commit);

    // ------------------------------------------------------------------- the cause

    // ------------------------------------------------------------------- two budgets

    // ------------------------------------------------------------------- landing (stoat#261)

    // ------------------------------------------------------------------- a restart

    [Fact]
    public void the_budget_view_counts_each_cause_and_names_the_pr_it_was_spent_on()
    {
        var view = FixBudgetView.Of([
            new FixAttemptReported(FixCauses.Own, 1, 2, "aaa1111", $"{Repo}#5852", "stoat-runner", Opened),
            new FixAttemptReported(FixCauses.BaseMoved, 1, 5, "bbb2222", $"{Repo}#5852", "stoat-runner", Opened, "5851aaa"),
            new FixAttemptReported(FixCauses.Own, 2, 2, "ccc3333", $"{Repo}#5852", "stoat-runner", Opened)
        ])!;

        view.Fix.ShouldBe(new FixBudgetCount(2, 2, 5852));
        view.Fix!.Spent.ShouldBeTrue();
        view.Rebase.ShouldBe(new FixBudgetCount(1, 5, 5852));
        view.Spent.ShouldBe([$"{Repo}#5852@aaa1111", $"{Repo}#5852@bbb2222+5851aaa", $"{Repo}#5852@ccc3333"]);
        FixBudgetView.Of([]).ShouldBeNull();
    }
}
