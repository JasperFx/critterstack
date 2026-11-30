using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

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

    private static RunnerNode issue(PullRequestView open, string status = "pr-open")
        => new("marten-tfm", "issue", status, false, null, Repo: Repo, Ref: $"{Repo}#5850", OpenPrs: 1, OpenPrNumbers: [open.Number], Prs: [open]);

    private static FollowUpState state(int used = 0, int rebases = 0, string? lastMergeable = "aaa1111", IReadOnlyList<PullRequestView>? mergedSince = null,
        params string[] resumed)
        => new(true, true, false, used, resumed.ToHashSet(), Rebases: rebases, LastMergeableHead: lastMergeable, MergedSince: mergedSince);

    // ------------------------------------------------------------------- the cause

    [Fact]
    public void a_conflict_on_an_unchanged_head_after_another_merge_is_the_base_moving_and_anything_else_is_the_agents()
    {
        var since = new[] { merged(5851, "5851aaa", 30) };

        FollowUps.CauseOf(conflicting(), "aaa1111", since).ShouldBe(FixCauses.BaseMoved);
        FollowUps.CauseOf(pr(mergeState: "behind"), "aaa1111", since).ShouldBe(FixCauses.BaseMoved);

        // A new head it pushed that conflicts, a conflict with nothing seen merged, a head never seen mergeable, and red CI: all its own.
        FollowUps.CauseOf(conflicting("bbb2222"), "aaa1111", since).ShouldBe(FixCauses.Own);
        FollowUps.CauseOf(conflicting(), "aaa1111", []).ShouldBe(FixCauses.Own);
        FollowUps.CauseOf(conflicting(), null, since).ShouldBe(FixCauses.Own);
        FollowUps.CauseOf(pr(checks: "failure"), "aaa1111", since).ShouldBe(FixCauses.Own);
    }

    [Fact]
    public void merged_since_is_the_prs_merged_to_the_same_base_in_the_same_repository_after_the_head_was_mergeable_oldest_first()
    {
        var other = new PullRequestView(9, PullRequestView.UrlFor("JasperFx/weasel", 9), "merged", null, null, [], null, null, null, "x",
            Opened.AddMinutes(40), "main");
        var all = new[] { merged(5853, "5853bbb", 50), merged(5851, "5851aaa", 30), merged(5840, "5840zzz", -10), other, merged(5851, "5851aaa", 30) };

        FollowUps.MergedSince(all, $"{Repo}#5852", pr(), Opened).Select(x => x.Number).ShouldBe([5851, 5853]);
        FollowUps.BaseTipOf(FollowUps.MergedSince(all, $"{Repo}#5852", pr(), Opened)).ShouldBe("5853bbb");
    }

    // ------------------------------------------------------------------- two budgets

    [Fact]
    public void a_conflict_caused_by_another_prs_merge_never_spends_the_nodes_fix_budget()
    {
        // Both of the agent's own fixes are spent; marten#5851 merging made its untouched head conflict.
        var decision = FollowUps.Decide(issue(conflicting()), state(used: 2, mergedSince: [merged(5851, "5851aaa", 30)]), 2);

        var resume = decision.Resume.ShouldNotBeNull();
        resume.Cause.ShouldBe(FixCauses.BaseMoved);
        resume.Attempt.ShouldBe(1);
        resume.MaxAttempts.ShouldBe(FollowUps.DefaultMaxRebases);
        resume.Budget.ShouldBe("rebase 1/5");
        resume.Key.ShouldBe($"{Repo}#5852@aaa1111+5851aaa");

        // The agent's own conflict, on a head it pushed, is still its fix budget, and that is spent.
        FollowUps.Decide(issue(conflicting("bbb2222")), state(used: 2, mergedSince: [merged(5851, "5851aaa", 30)]), 2)
            .NeedsPerson.ShouldBe("#5852 conflicts with main after 2 fix attempts — needs a person");
    }

    [Fact]
    public void a_busy_base_never_rebases_one_head_twice_for_the_same_base_tip()
    {
        var once = new[] { merged(5851, "5851aaa", 30) };
        var spent = $"{Repo}#5852@aaa1111+5851aaa";

        // Resumed to rebase onto 5851aaa and pushed nothing: the same pair is a person's.
        FollowUps.Decide(issue(conflicting()), state(rebases: 1, mergedSince: once, resumed: spent), 2)
            .NeedsPerson.ShouldBe("#5852 conflicts with main: its agent was resumed to rebase aaa1111 onto 5851aaa and pushed nothing new — needs a person");

        // Another merge lands: a new tip buys one more rebase of the same head.
        var twice = FollowUps.Decide(issue(conflicting()), state(rebases: 1, mergedSince: [.. once, merged(5853, "5853bbb", 50)], resumed: spent), 2)
            .Resume.ShouldNotBeNull();
        twice.Budget.ShouldBe("rebase 2/5");
        twice.BaseTip.ShouldBe("5853bbb");

        // And the budget is the bound however busy the base: five rebases, then a person.
        FollowUps.Decide(issue(conflicting()), state(rebases: 5, mergedSince: [merged(5860, "5860ccc", 90)]), 2)
            .NeedsPerson!.ShouldContain("--max-rebases");
        FollowUps.Decide(issue(conflicting()), state(rebases: 5, mergedSince: [merged(5860, "5860ccc", 90)]), 2, maxRebases: 6)
            .Resume!.Budget.ShouldBe("rebase 6/6");
    }

    [Fact]
    public void a_rebase_resume_tells_the_agent_it_is_not_counted_against_its_fixes()
    {
        var resume = FollowUps.Decide(issue(conflicting()), state(mergedSince: [merged(5851, "5851aaa", 30)]), 2).Resume!;

        var text = FollowUps.Prompt(resume, "/w/marten-tfm", "stoat/plan/marten-tfm", ["#5851"]);
        text.ShouldContain("rebase 1 of 5");
        text.ShouldContain("not counted against your fixes");
        text.ShouldContain("after #5851 merged there");
    }

    // ------------------------------------------------------------------- landing (stoat#261)

    [Fact]
    public void a_landing_nodes_conflicting_pr_is_followed_up_like_one_in_pr_open()
    {
        // weasel-tfm accepted as partial (or its issue closed by hand) while its PR is open: done for the card, not for its dependents.
        var landing = issue(conflicting(), status: "done");
        UpstreamIssues.IsLanding(landing).ShouldBeTrue();

        var resume = FollowUps.Decide(landing, state(mergedSince: [merged(5851, "5851aaa", 30)]), 2).Resume.ShouldNotBeNull();
        resume.Kind.ShouldBe(FollowUpKind.Rebase);
        resume.Budget.ShouldBe("rebase 1/5");

        FollowUps.Decide(issue(pr(checks: "failure"), status: "done"), state(), 2).Resume!.Kind.ShouldBe(FollowUpKind.FixCi);

        // Done with its PR merged is done: nothing to follow up.
        var landed = issue(pr(state: "merged", mergedAt: Opened), status: "done") with { OpenPrs = 0, OpenPrNumbers = [] };
        FollowUps.Decide(landed, state(), 2).ShouldBe(FollowUpDecision.Nothing);
    }

    // ------------------------------------------------------------------- a restart

    [Fact]
    public void a_runner_restart_never_forgets_a_pr_its_agent_opened()
    {
        // The runner restarted: nothing in its memory, but the node's latest claim is this runner identity's.
        var node = issue(pr(checks: "failure")) with { LastClaimAgent = "stoat-runner", LastClaimSession = "s1", LastClaimAt = Opened };

        var rebuilt = FollowUps.Rebuild(node, "stoat-runner", Repo);
        rebuilt.LaunchedHere.ShouldBeTrue();
        rebuilt.Since.ShouldBe(Opened);

        var after = new FollowUpState(rebuilt.LaunchedHere, true, false, rebuilt.Used, rebuilt.Spent, Rebases: rebuilt.Rebases);
        FollowUps.Decide(node, after, 2).Resume.ShouldNotBeNull().Kind.ShouldBe(FollowUpKind.FixCi);

        // Another runner's claim, or a node in another repository, is not this runner's to look after.
        FollowUps.Rebuild(node with { LastClaimAgent = "someone" }, "stoat-runner", Repo).LaunchedHere.ShouldBeFalse();
        FollowUps.Rebuild(node, "stoat-runner", "JasperFx/weasel").LaunchedHere.ShouldBeFalse();
    }

    [Fact]
    public void a_rebuilt_budget_carries_the_spent_heads_so_a_restart_never_resumes_one_twice()
    {
        var node = issue(pr(checks: "failure")) with
        {
            LastClaimAgent = "stoat-runner",
            FixBudget = FixBudgetView.Of([
                new FixAttemptReported(FixCauses.Own, 1, 2, "aaa1111", $"{Repo}#5852", "stoat-runner", Opened)
            ])
        };

        var rebuilt = FollowUps.Rebuild(node, "stoat-runner", Repo);
        rebuilt.Used.ShouldBe(1);
        FollowUps.Decide(node, new FollowUpState(true, true, false, rebuilt.Used, rebuilt.Spent), 2)
            .NeedsPerson!.ShouldContain("pushed nothing new");
    }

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

/// <summary>stoat#262 in the store: the budget is on the node's claim stream, outlives its claims, and a restarted runner reads it back.</summary>
public class FixBudgetStoreTests : IAsyncLifetime
{
    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("fix-budget");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private CancellationToken ct => TestContext.Current.CancellationToken;

    private const string Document =
        """
        schema: 1
        plan: train
        repos:
          marten: JasperFx/marten
        nodes:
          - id: marten-tfm
            kind: issue
            repo: marten
            issue: 5850
        """;

    private static readonly string Key = NodeClaim.KeyFor("train", "marten-tfm");

    private Task<FixAttemptResult> report(string cause, int attempt, int max, string head, string? tip = null)
        => _host.Bus.InvokeAsync<FixAttemptResult>(new ReportFixAttempt(Key, cause, attempt, max, head, "JasperFx/marten#5852", "stoat-runner", tip), ct);

    /// <summary>The node as a restarted runner reads it: the status, as JSON, through the runner's own parser.</summary>
    private async Task<RunnerNode> served()
    {
        var status = PlanStatus.For((await _host.Plans.LoadAsync(ct)).Find("train")!, await _host.Reader.LoadAsync(ct));
        var json = JsonSerializer.SerializeToElement(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return RunPlanCommand.RunnerNodesFor(json, new Dictionary<string, string> { ["marten-tfm"] = "JasperFx/marten" }).Single();
    }

    [Fact]
    public async Task a_runner_restart_never_resets_a_nodes_fix_budget()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("train", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await report(FixCauses.Own, 1, 2, "aaa1111")).Recorded.ShouldBeFalse("no agent ever held the node, so none was resumed");

        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "train", "marten-tfm", "stoat-runner", TimeSpan.FromMinutes(30), "s1"), ct)).Succeeded.ShouldBeTrue();
        (await report(FixCauses.Own, 1, 2, "aaa1111")).Recorded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ReleaseResult>(new ReleaseNode(Key, "stoat-runner"), ct)).Released.ShouldBeTrue();

        // The runner re-claims the node to resume its agent: a fresh claim keeps the budget.
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "train", "marten-tfm", "stoat-runner", TimeSpan.FromMinutes(30), "s1"), ct)).Succeeded.ShouldBeTrue();
        (await report(FixCauses.Own, 2, 2, "bbb2222")).Recorded.ShouldBeTrue();
        (await report(FixCauses.BaseMoved, 1, 5, "ccc3333", "5851aaa")).Recorded.ShouldBeTrue();

        // The runner restarts: everything it knows comes from the store.
        var node = await served();
        node.FixBudget.ShouldNotBeNull();
        node.FixBudget.Fix.ShouldBe(new FixBudgetCount(2, 2, 5852));
        node.FixBudget.Rebase.ShouldBe(new FixBudgetCount(1, 5, 5852));
        node.LastClaimAgent.ShouldBe("stoat-runner");
        node.LastClaimAt.ShouldNotBeNull();

        var rebuilt = FollowUps.Rebuild(node, "stoat-runner", "JasperFx/marten");
        rebuilt.LaunchedHere.ShouldBeTrue();
        rebuilt.Used.ShouldBe(2);
        rebuilt.Rebases.ShouldBe(1);

        // Its PR is red on a new head: the two fixes it spent before the restart are still spent.
        var red = new PullRequestView(5852, PullRequestView.UrlFor("JasperFx/marten", 5852), "open", "failure", null, ["test"], null, "mergeable",
            "unstable", "ddd4444", null, "main");
        var decision = FollowUps.Decide(node with { Status = "pr-open", Prs = [red], OpenPrs = 1 },
            new FollowUpState(rebuilt.LaunchedHere, true, false, rebuilt.Used, rebuilt.Spent, Rebases: rebuilt.Rebases), 2);
        decision.NeedsPerson.ShouldBe("CI red on #5852 (test) after 2 fix attempts — needs a person");
    }

    [Fact]
    public async Task a_given_back_attempt_and_a_restart_of_the_node_take_the_budget_back_on_the_store_too()
    {
        (await _host.Bus.InvokeAsync<PlanCommandResult>(new ImportPlan("train", Document, "seed"), ct)).Succeeded.ShouldBeTrue();
        (await _host.Bus.InvokeAsync<ClaimResult>(new ClaimNode(Key, "train", "marten-tfm", "stoat-runner", TimeSpan.FromMinutes(30)), ct)).Succeeded.ShouldBeTrue();
        (await report(FixCauses.Own, 1, 2, "aaa1111")).Recorded.ShouldBeTrue();
        (await report(FixCauses.BaseMoved, 1, 5, "aaa1111", "5851aaa")).Recorded.ShouldBeTrue();
        (await report("mine", 1, 2, "aaa1111")).Recorded.ShouldBeFalse();

        // A usage limit stopped the rebase: given back, by its key.
        (await _host.Bus.InvokeAsync<FixAttemptResult>(new GiveBackFixAttempts(Key, "stoat-runner", "JasperFx/marten#5852@aaa1111+5851aaa"), ct)).Recorded.ShouldBeTrue();
        var node = await served();
        node.FixBudget!.Rebase.ShouldBeNull();
        node.FixBudget.Fix!.Used.ShouldBe(1);
        node.FixBudget.Spent.ShouldBe(["JasperFx/marten#5852@aaa1111"]);

        // A person restarts the node: it starts over.
        (await _host.Bus.InvokeAsync<FixAttemptResult>(new GiveBackFixAttempts(Key, "jeremy"), ct)).Recorded.ShouldBeTrue();
        (await served()).FixBudget.ShouldBeNull();
        (await _host.Bus.InvokeAsync<FixAttemptResult>(new GiveBackFixAttempts(Key, "jeremy"), ct)).Recorded.ShouldBeFalse("nothing left to clear appends nothing");
    }
}
