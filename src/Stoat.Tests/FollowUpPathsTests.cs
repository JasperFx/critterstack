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
/// #248: with CI off an untested conflict resolution resumes its agent to run the commit gate on its head (stoat#268), and a stale gate is re-armed
/// once per pass that went stale (stoat#256).
/// </summary>
public class FollowUpPathsTests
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
    public void an_untested_resolution_resumes_its_agent_to_run_the_commit_gate_with_ci_off()
    {
        var off = new CiOffView("Actions queue gates only a release", "jeremy", DateTimeOffset.UtcNow, "CommitGate", "./build.sh CommitGate");
        LocalGateView gate(string state) => new("CommitGate", "./build.sh CommitGate", RepositoryGateRoles.Commit, false, false, state,
            "stoat gate run net11/weasel-tfm --step CommitGate");
        var resolved = pr(head: "bbb2222", resolvedAt: "bbb2222cafe", resolvedUntested: true);

        var resume = FollowUps.Decide(issue(resolved, off, [gate(LocalGateStates.NotRun)]), state(), 2).Resume.ShouldNotBeNull();
        resume.Kind.ShouldBe(FollowUpKind.TestResolution);
        resume.Cause.ShouldBe(FixCauses.Own);
        resume.Problem.ShouldBe("#790 was resolved at bbb2222, not tested");
        var prompt = FollowUps.Prompt(resume, "/w/weasel-tfm", Own, []);
        prompt.ShouldContain("Run the repository's commit gate on that head, and do nothing else: stoat gate run net11/weasel-tfm --step CommitGate");
        prompt.ShouldContain("stoat gate exec net11/weasel-tfm --step CommitGate -- <the scoped command>");
        prompt.ShouldContain("Change no code for this");
        prompt.ShouldContain("CI is OFF on purpose");

        // Running is in hand; with no commit gate declared, or no agent to resume, it is said in the callout.
        FollowUps.Decide(issue(resolved, off, [gate(LocalGateStates.Running)]), state(), 2).InHand.ShouldBe("#790 was resolved at bbb2222, not tested: CommitGate is running");
        FollowUps.Decide(issue(resolved, off with { Gate = null }, []), state(), 2).NeedsPerson
            .ShouldBe("#790 was resolved at bbb2222, not tested, and with CI off and no commit gate declared nothing can test it — a person tests it");
        FollowUps.Decide(issue(resolved, off, [gate(LocalGateStates.NotRun)]), state(canResume: false), 2).NeedsPerson
            .ShouldBe("#790 was resolved at bbb2222, not tested, and this run's launcher cannot resume the agent that opened it — needs a person");

        // With CI on nothing is untested this way: CI runs on every head.
        FollowUps.Decide(issue(pr(head: "bbb2222", resolvedAt: "bbb2222cafe")), state(), 2).ShouldBe(FollowUpDecision.Nothing);
    }

    [Fact]
    public void a_new_dirty_pass_going_stale_is_never_mistaken_for_one_already_rearmed()
    {
        var first = DateTimeOffset.Parse("2026-11-12T10:00:00Z");
        RunnerNode gate(DateTimeOffset at, string? provenAt = null) => new("jfx-gate", "test-run-gate", "stale", true, null, ProvenAt: provenAt,
            ProofCommit: "96b9202aa", ObservedAt: at);

        // A dirty pass has no ProvenAt: keyed on that alone, every later dirty pass read as the one already re-armed, and kept its spent attempts.
        GateStaleness.RearmKey(gate(first)).ShouldNotBe(GateStaleness.RearmKey(gate(first.AddHours(2))));
        GateStaleness.RearmKey(gate(first)).ShouldBe(GateStaleness.RearmKey(gate(first)), "the same pass is re-armed once");
        GateStaleness.RearmKey(gate(first, "96b9202aa")).ShouldNotBe(GateStaleness.RearmKey(gate(first, "c0ffee000")));

        // The runner reads the pass's time off the status it is served.
        var status = JsonSerializer.SerializeToElement(new
        {
            nodes = new[] { new { id = "jfx-gate", kind = "test-run-gate", status = "stale", ready = true, observedAt = first } }
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        RunPlanCommand.RunnerNodesFor(status, new Dictionary<string, string>()).Single().ObservedAt.ShouldBe(first);
    }
}
