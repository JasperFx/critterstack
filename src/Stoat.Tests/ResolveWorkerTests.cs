using System.Text.Json;
using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.Claims;
using Stoat.Coordination.Gates;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Leads;
using Stoat.Coordination.PlanRunners;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Repositories;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#266 (#248 case 1.3, decisions 2 and 3): a conflicting PR whose agent cannot be resumed gets a fresh <c>resolve</c> worker, only on the runner's
/// own <c>stoat/{plan}/{node}</c> branch, spending the budget its cause picks.
/// </summary>
public class ResolveWorkerTests
{
    private const string Repo = "JasperFx/weasel";
    private const string Own = "stoat/net11/weasel-tfm";

    private static PullRequestView pr(string head = "aaa1111", string? mergeable = "mergeable", string? mergeState = "clean", string? checks = "success",
        string? resolvedAt = null, bool resolvedUntested = false)
        => new(790, PullRequestView.UrlFor(Repo, 790), "open", checks, null, checks == "failure" ? ["test"] : [], null, mergeable, mergeState, head,
            null, "main", ResolvedAt: resolvedAt, ResolvedUntested: resolvedUntested);

    private static PullRequestView conflicting(string head = "aaa1111") => pr(head, "conflicting", "dirty");

    private static RunnerNode issue(PullRequestView open, CiOffView? ciOff = null, IReadOnlyList<LocalGateView>? gates = null)
        => new("weasel-tfm", "issue", "pr-open", false, null, Repo: Repo, Ref: $"{Repo}#788", OpenPrs: 1, OpenPrNumbers: [open.Number], Prs: [open],
            CiOff: ciOff, LocalGates: gates);

    private static FollowUpState state(int used = 0, bool canResume = true, FixGrant? granted = null, string? headBranch = Own, params string[] resumed)
        => new(true, canResume, false, used, resumed.ToHashSet(), Granted: granted, HeadBranch: headBranch, OwnBranch: Own);

    [Fact]
    public void the_runner_never_pushes_to_a_branch_it_did_not_name()
    {
        var conflict = issue(conflicting());

        // A person's branch, a fork's head (or one GitHub would not name), or no own branch at all: a person's, never a worker's.
        foreach (var head in new[] { "jeremy/weasel-tfm", null, "stoat/net11/weasel-tfm-2" })
        {
            var decision = FollowUps.Decide(conflict, state(canResume: false, headBranch: head), 2);
            decision.Resume.ShouldBeNull($"head branch {head ?? "(unknown)"}");
            decision.NeedsPerson.ShouldNotBeNull().ShouldContain("is not the runner's own 'stoat/net11/weasel-tfm', so no worker is sent to it — needs a person");
        }

        // Red CI is the agent's own work: no fresh worker is sent to fix someone's code, only to rebase the runner's branch.
        FollowUps.Decide(issue(pr(checks: "failure")), state(canResume: false), 2).NeedsPerson
            .ShouldBe("CI red on #790 (test), and this run's launcher cannot resume the agent that opened it — needs a person");

        // Its own branch: a fresh resolve worker, told to push there and nowhere else.
        var resume = FollowUps.Decide(conflict, state(canResume: false), 2).Resume.ShouldNotBeNull();
        resume.Fresh.ShouldBeTrue();
        resume.Kind.ShouldBe(FollowUpKind.Rebase);
        var prompt = FollowUps.Prompt(resume, "/w/weasel-tfm", Own, ["#792"]);
        prompt.ShouldContain("You are a resolve worker for coordination plan node 'weasel-tfm'");
        prompt.ShouldContain($"checked out at the PR's head branch {Own}");
        prompt.ShouldContain($"git push --force-with-lease origin {Own}");
        prompt.ShouldContain("Never push any other branch, never open a new pull request, never merge");
        prompt.ShouldContain("REGENERATED with the repository's own");
        prompt.ShouldContain("after #792 merged there");

        // Once per head, like a resume: one that pushed nothing new is a person's.
        FollowUps.Decide(conflict, state(used: 1, canResume: false, resumed: $"{Repo}#790@aaa1111"), 2).NeedsPerson
            .ShouldBe("#790 conflicts with main: its resolve worker was sent on aaa1111 and pushed nothing new — needs a person");
    }

    [Fact]
    public void a_resolve_worker_is_never_launched_for_an_agent_that_can_be_resumed()
    {
        var resume = FollowUps.Decide(issue(conflicting()), state(canResume: true), 2).Resume.ShouldNotBeNull();
        resume.Fresh.ShouldBeFalse();
        FollowUps.Prompt(resume, "/w/weasel-tfm", Own, []).ShouldStartWith("Your pull request #790 in JasperFx/weasel");

        // Spends the budget its cause picks, as a resume would: a conflict from another PR's merge is a rebase, not a fix.
        var merged = new PullRequestView(792, PullRequestView.UrlFor(Repo, 792), "merged", null, null, [], null, null, null, "h792",
            DateTimeOffset.UtcNow, "main", MergeCommit: "792aaaa");
        var rebase = FollowUps.Decide(issue(conflicting()), state(used: 2, canResume: false) with { LastMergeableHead = "aaa1111", MergedSince = [merged] }, 2)
            .Resume.ShouldNotBeNull();
        rebase.Fresh.ShouldBeTrue();
        rebase.Cause.ShouldBe(FixCauses.BaseMoved);
        rebase.Budget.ShouldBe("rebase 1/5");
    }
}
