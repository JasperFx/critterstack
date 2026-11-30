using Shouldly;
using Stoat.Coordination;
using Stoat.Coordination.GitHub;
using Stoat.Coordination.Observations;
using Stoat.Coordination.Plans;
using Stoat.Coordination.Runner;

namespace Stoat.Tests;

/// <summary>
/// stoat#260 (design #248, case 3.3-3.6, decisions 8-11), from bobcat#819 on nov-11: main went red on <c>bobcat-core-tfm</c>'s merge, the
/// runner said so in a terminal and resumed nobody, and the lead opened the workflow PR by hand. Now the runner in that repository adds
/// the fix as a node a person approves, ahead of the PRs the red holds. Each test refuses one wrong answer.
/// </summary>
public class BaseFixTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);
    private const string Plan = "bobcat-net11";
    private const string Repo = "JasperFx/bobcat";
    private const string SquashSha = "7c438f1aa0b1c2d3e4f5";
    private const string Runner = "runner:stoat-runner";

    private StoatHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await StoatHost.StartAsync("base-fix");

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static CancellationToken ct => TestContext.Current.CancellationToken;

    private Task<PlanCommandResult> send(object command) => _host.Bus.InvokeAsync<PlanCommandResult>(command, ct);

    // #800 closed by #819 (squash merged as 7c438f1, where main turned red on build); #821 open and red on the same check, so red only because
    // main is; #830 open with no PR yet: not started.
    private static string sweep(string mainSha = SquashSha, string mainState = "FAILURE", string prState = "FAILURE") =>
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
                    "headRefOid": "aaaa819", "mergedAt": "2026-11-11T08:58:00Z", "mergeCommit": { "oid": "{{SquashSha}}" },
                    "commits": { "nodes": [] } }
                ] }
              },
              "i821": {
                "__typename": "PullRequest", "state": "OPEN", "title": "Aspire testing", "isDraft": false, "merged": false,
                "mergeable": "MERGEABLE", "mergeStateStatus": "UNSTABLE", "baseRefName": "main", "headRefOid": "bbbb821",
                "labels": { "nodes": [] },
                "commits": { "nodes": [{ "commit": { "statusCheckRollup": { "state": "{{prState}}", "contexts": {
                  "totalCount": 1, "checkRunCountsByState": [], "statusContextCountsByState": [],
                  "nodes": [
                    { "__typename": "CheckRun", "id": "CR_pr_build", "name": "build", "conclusion": "{{(prState == "FAILURE" ? "FAILURE" : "SUCCESS")}}", "status": "COMPLETED" }
                  ] } } } }] }
              },
              "i830": {
                "__typename": "Issue", "state": "OPEN", "title": "Docs for net11",
                "assignees": { "nodes": [] }, "labels": { "nodes": [] },
                "closedByPullRequestsReferences": { "nodes": [] }
              }
            }
          }
        }
        """;

    private const string Document =
        """
        schema: 1
        plan: bobcat-net11
        repos:
          bobcat: JasperFx/bobcat
        nodes:
          - id: bobcat-core-tfm
            kind: issue
            repo: bobcat
            issue: 800
          - id: bobcat-aspire-testing
            kind: pr
            repo: bobcat
            pr: 821
            merge: merge-on-green
          - id: bobcat-docs
            kind: issue
            repo: bobcat
            issue: 830
        """;

    private static readonly string Green = sweep(mainSha: "0000aaa", mainState: "SUCCESS", prState: "SUCCESS");

    /// <summary>What the sweep saw: main green, then red at the squash merge. <paramref name="after"/> is a later read.</summary>
    private static ObservationStores observed(string? after = null)
    {
        var github = new GitHubStatusCache();
        foreach (var observation in GitHubGraph.ParseResponse("JasperFx", "bobcat", sweep(), Now)) github.Upsert(observation);

        var counts = new CheckCountsCache();
        counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", Green)!, Now.AddMinutes(-1));
        counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", sweep())!, Now);
        foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", sweep())) counts.Record(key, live);
        if (after is not null)
        {
            counts.RecordBase(GitHubGraph.ParseDefaultBranch("JasperFx", "bobcat", after)!, Now.AddMinutes(10));
            foreach (var (key, live) in GitHubGraph.ParseLive("JasperFx", "bobcat", after)) counts.Record(key, live);
        }

        return ObservationStores.Empty() with { GitHub = github, CheckCounts = counts };
    }

    private sealed class Observed(ObservationStores stores) : IObservationReader
    {
        public Task<ObservationStores> LoadAsync(CancellationToken ct) => Task.FromResult(stores);
    }

    private async Task<PlanStatusView> status(ObservationStores? stores = null)
        => PlanStatus.ForAll(await _host.Plans.LoadAsync(ct), stores ?? observed())[Plan];

    private Task seed() => send(new ImportPlan(Plan, Document, "seed"));

    /// <summary>What the runner in JasperFx/bobcat sends: the endpoint's own path, over the status as the sweep saw it.</summary>
    private Task<(BaseFixAnswer? Answer, IReadOnlyList<string> Errors, bool NotFound)> propose(string by = Runner, bool fromAgent = true,
        ObservationStores? stores = null)
        => BaseFixEndpoints.ProposeAsync(_host.Bus, _host.Plans, new Observed(stores ?? observed()), Plan, "bobcat-core-tfm", by, fromAgent, null, ct);

    private static RunnerNode runnerNode(NodeStatusView view, string repo = Repo)
        => new(view.Id, view.Kind, view.Status, view.Ready, null, Repo: repo, Approved: view.ApprovedForAgents is not null, ClaimedBy: view.ClaimedBy,
            Ref: view.Ref, Merge: view.Merge, Checks: view.Prs?.FirstOrDefault()?.Checks, Prs: view.Prs, Unmet: view.Unmet,
            LastClaimAgent: view.LastClaimAgent, LastClaimSession: view.LastClaimSession, BrokeBase: view.BrokeBase, BaseFix: view.BaseFix,
            OpenPrs: view.OpenPrs?.Count ?? 0, OpenPrNumbers: view.OpenPrs);

    // ------------------------------------------------------------------- the node

    [Fact]
    public async Task the_proposal_is_an_unbound_manual_review_issue_whose_brief_names_the_red_and_carries_its_marker()
    {
        await seed();

        var (answer, errors, _) = await propose();
        errors.ShouldBeEmpty();
        answer!.ShouldBe(answer with { Node = $"{Plan}/bobcat-core-tfm-fix-main", Added = true });

        var fix = (await status()).Nodes.Single(x => x.Id == "bobcat-core-tfm-fix-main");
        fix.Kind.ShouldBe("issue");
        fix.Ref.ShouldBeNull();
        fix.Merge.ShouldBe("manual-review");
        fix.Title.ShouldBe("Fix main: red since 7c438f1 after #819");
        fix.BaseFix.ShouldBe(new BaseFixView(Repo, "main", SquashSha, "bobcat-core-tfm", Runner, fix.BaseFix!.ProposedAt, false, null, false));

        var brief = (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.Nodes.Single(x => x.Id == fix.Id).Brief!;
        brief.ShouldContain("[#819](https://github.com/JasperFx/bobcat/pull/819)");
        brief.ShouldContain("Failing checks: `build`.");
        brief.ShouldContain("Fix it on `main` in a new PR; do not revert #819 unless a person says so.");
        brief.ShouldContain("`workflow` scope");
        brief.ShouldEndWith(BaseBreaks.Marker(Repo, SquashSha));

        // The marker takes the person's need away (stoat#259), and the attribution stays on the card.
        var broke = (await status()).Nodes.Single(x => x.Id == "bobcat-core-tfm");
        broke.BrokeBase!.FixNode.ShouldBe($"{Plan}/bobcat-core-tfm-fix-main");
        broke.Needs.ShouldNotContain(NodeNeeds.FixBase);
    }

    [Fact]
    public async Task the_runner_never_proposes_a_second_fix_for_the_same_red_commit()
    {
        await seed();
        (await propose()).Answer!.Added.ShouldBeTrue();

        // Asked again (a second runner, a restart, the person's button): the existing fix is the answer, and nothing is appended.
        var again = (await propose(by: "Jeremy D. Miller", fromAgent: false)).Answer!;
        again.ShouldBe(new BaseFixAnswer($"{Plan}/bobcat-core-tfm-fix-main", false, []));

        // Even a command built from a stale status, before the first was read, appends nothing: the store decides on the marker.
        var raced = new ProposeBaseFix(Plan, new NodeSpec { Id = "another-fix", Kind = "issue", Repo = Repo, Brief = $"again {BaseBreaks.Marker(Repo, SquashSha)}" },
            Repo, "main", SquashSha, "bobcat-core-tfm", [], Runner, FromAgent: true);
        (await send(raced)).EventsAppended.ShouldBe(0);

        (await status()).Nodes.Count(x => x.BaseFix is not null).ShouldBe(1);

        // And the runner asks once per red: its decision is empty once the fix exists, and one red two nodes share is one proposal.
        var nodes = (await status()).Nodes.Select(x => runnerNode(x)).ToList();
        BaseFixes.ToPropose(nodes, Repo).ShouldBeEmpty();

        var red = new BrokeBaseView(Repo, "main", SquashSha, 819, PullRequestView.UrlFor(Repo, 819), ["build"], [], Now);
        BaseFixes.ToPropose([new RunnerNode("a", "issue", "done", false, null, BrokeBase: red), new RunnerNode("b", "issue", "done", false, null, BrokeBase: red)], Repo)
            .ShouldBe(["a"]);
        // A runner in another repository leaves it to the runner in that one.
        BaseFixes.ToPropose([new RunnerNode("a", "issue", "done", false, null, BrokeBase: red)], "JasperFx/wolverine").ShouldBeEmpty();
    }

    [Fact]
    public async Task a_proposed_base_fix_is_never_launched_without_a_persons_go_ahead()
    {
        await seed();
        await send(new SetRealizeIssues(Plan, true, "Jeremy D. Miller"));
        await propose();

        var fix = (await status()).Nodes.Single(x => x.BaseFix is not null);
        fix.Ready.ShouldBeTrue();
        fix.ApprovedForAgents.ShouldBeNull();
        fix.Approvable.ShouldBeTrue();

        var config = new RunnerConfig(2, 2, Repo, RealizeIssues: true);
        var unapproved = ChapterRun.Decide([runnerNode(fix)], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config);
        unapproved.Spawn.ShouldBeEmpty();
        unapproved.Realize.ShouldBeNull();

        // A runner can never give it one: the go-ahead is a person's, and an agent cannot add the node on merge-on-green either.
        var refused = await send(new ProposeBaseFix(Plan,
            new NodeSpec { Id = "sneaky-fix", Kind = "issue", Repo = Repo, Merge = "merge-on-green", Brief = BaseBreaks.Marker(Repo, "0therred") },
            Repo, "main", "0therred", "bobcat-core-tfm", [], Runner, FromAgent: true));
        refused.Succeeded.ShouldBeFalse();

        // A person's go-ahead, and it is launched like any unbound issue: realized first.
        await send(new ApproveNodeForAgents(Plan, fix.Id, "Jeremy D. Miller"));
        var approved = (await status()).Nodes.Single(x => x.Id == fix.Id);
        ChapterRun.Decide([runnerNode(approved)], new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>(), config)
            .Realize.ShouldBe([fix.Id]);
    }

    // ------------------------------------------------------------------- what waits on it

    [Fact]
    public async Task a_proposed_base_fix_never_holds_work_that_has_not_started()
    {
        await seed();
        var answer = (await propose()).Answer!;

        // #821 is red only because main is; bobcat-docs has no PR yet, so it does its work on a red main and its PR is held later.
        answer.Held.ShouldBe(["bobcat-aspire-testing"]);
        var nodes = (await status()).Nodes;
        nodes.Single(x => x.Id == "bobcat-docs").DependsOn.ShouldBeEmpty();
        nodes.Single(x => x.Id == "bobcat-core-tfm").DependsOn.ShouldBeEmpty();

        // A PR red on its own account is not held either: only one whose every failing check fails on main.
        var ownRed = new PullRequestView(9, PullRequestView.UrlFor(Repo, 9), "open", "failure", null, ["lint"], null, null, null, null, null, "main",
            BaseRed: new BaseRedView("main", ["build"], [], SquashSha, null, Now, true));
        BaseFixes.Held([new NodeStatusView("own-red", "pr", "x", "open", false, null, null, null, null, null, null, []) { Repository = Repo, Prs = [ownRed] }], Repo)
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task a_held_merge_on_green_pr_waits_on_the_base_fix_node()
    {
        await seed();
        await propose();

        var held = (await status()).Nodes.Single(x => x.Id == "bobcat-aspire-testing");
        held.DependsOn.ShouldContain("bobcat-core-tfm-fix-main");
        held.Unmet.ShouldBe(["bobcat-core-tfm-fix-main"]);
        held.Stance.ShouldBe(Stances.Waiting);
        held.BlockedBy!.ShouldContain(x => x.Id == "bobcat-core-tfm-fix-main");

        // Main goes green under it by some other route and the PR is green: merge-on-green still waits until the fix node is done.
        var greenNow = (await status(observed(after: Green))).Nodes.Single(x => x.Id == "bobcat-aspire-testing");
        var step = MergeOnGreen.Decide(runnerNode(greenNow) with { Checks = "success" })!;
        step.Action.ShouldBe(MergeAction.Hold);
        step.Why.ShouldContain("bobcat-core-tfm-fix-main");
    }

    // ------------------------------------------------------------------- withdrawal

    [Fact]
    public async Task a_runners_untouched_proposal_is_withdrawn_once_main_is_green_another_way_unlinking_first_and_saying_why()
    {
        await seed();
        await propose();

        // Still red: nothing to withdraw.
        BaseFixes.ToWithdraw((await status()).Nodes.Select(x => runnerNode(x)).ToList(), Runner).ShouldBeEmpty();

        var green = (await status(observed(after: Green))).Nodes.Select(x => runnerNode(x)).ToList();
        green.Single(x => x.Id == "bobcat-core-tfm-fix-main").BaseFix!.Resolved.ShouldBeTrue();
        BaseFixes.ToWithdraw(green, Runner).ShouldBe(["bobcat-core-tfm-fix-main"]);
        // Another runner identity's proposal is not this one's.
        BaseFixes.ToWithdraw(green, "runner:someone-else").ShouldBeEmpty();

        var withdrawn = await send(new WithdrawBaseFix(Plan, "bobcat-core-tfm-fix-main", "main went green without it", Runner));
        withdrawn.Errors.ShouldBeEmpty();

        var document = (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!;
        document.Nodes.ShouldNotContain(x => x.Id == "bobcat-core-tfm-fix-main");
        document.Nodes.Single(x => x.Id == "bobcat-aspire-testing").DependsOn.ShouldBeEmpty();
        document.Notes.Last().Text.ShouldContain("main went green without it");
        document.Notes.Last().By.ShouldBe(Runner);
    }

    [Fact]
    public async Task the_runner_never_withdraws_a_base_fix_a_person_touched()
    {
        await seed();
        await propose();

        // A person's note on it, and the runner's own edits before that, which are not a person's.
        await send(new AddPlanNote(Plan, "bobcat-core-tfm-fix-main", "I'll take this one", null, "Jeremy D. Miller"));

        var green = (await status(observed(after: Green))).Nodes.Select(x => runnerNode(x)).ToList();
        green.Single(x => x.Id == "bobcat-core-tfm-fix-main").BaseFix!.ShouldBe(green.Single(x => x.Id == "bobcat-core-tfm-fix-main").BaseFix! with
        {
            Touched = true, TouchedBy = "Jeremy D. Miller", Resolved = true
        });
        BaseFixes.ToWithdraw(green, Runner).ShouldBeEmpty();

        // The store refuses it too, whatever a stale read said.
        (await send(new WithdrawBaseFix(Plan, "bobcat-core-tfm-fix-main", "green", Runner))).Succeeded.ShouldBeFalse();
        (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.Nodes.ShouldContain(x => x.Id == "bobcat-core-tfm-fix-main");

        // Approved, bound or claimed is touched by the status's own facts; a person's own proposal is never a runner's to take back.
        var fix = green.Single(x => x.Id == "bobcat-core-tfm-fix-main") with { BaseFix = green.Single(x => x.Id == "bobcat-core-tfm-fix-main").BaseFix! with { Touched = false } };
        BaseFixes.ToWithdraw([fix], Runner).ShouldBe([fix.Id]);
        BaseFixes.ToWithdraw([fix with { Approved = true }], Runner).ShouldBeEmpty();
        BaseFixes.ToWithdraw([fix with { Ref = $"{Repo}#900" }], Runner).ShouldBeEmpty();
        BaseFixes.ToWithdraw([fix with { LastClaimAgent = "stoat-runner" }], Runner).ShouldBeEmpty();
        BaseFixes.ToWithdraw([fix with { BaseFix = fix.BaseFix! with { ProposedBy = "Jeremy D. Miller" } }], Runner).ShouldBeEmpty();
    }

    [Fact]
    public async Task a_persons_go_ahead_or_change_marks_the_proposal_touched_and_the_runners_own_links_never_do()
    {
        await seed();
        await propose();
        (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.BaseFixes["bobcat-core-tfm-fix-main"].Touched.ShouldBeFalse();

        await send(new ApproveNodeForAgents(Plan, "bobcat-core-tfm-fix-main", "Jeremy D. Miller"));

        var kept = (await _host.Plans.LoadAsync(ct)).Find(Plan)!.Document!.BaseFixes["bobcat-core-tfm-fix-main"];
        kept.Touched.ShouldBeTrue();
        kept.TouchedBy.ShouldBe("Jeremy D. Miller");
    }

    [Fact]
    public async Task a_red_main_the_status_cannot_attribute_is_never_proposed_for()
    {
        await seed();

        // A Stoat that has not seen main turn red at #819's merge (a restart) attributes the red to nobody, so nothing is proposed.
        var (answer, errors, _) = await propose(stores: ObservationStores.Empty());
        answer.ShouldBeNull();
        errors.Single().ShouldContain("did not turn its repository's default branch red");
        (await status()).Nodes.ShouldNotContain(x => x.BaseFix != null);
    }

    // ------------------------------------------------------------------- resuming the agent that merged it

    private static readonly RunnerNode ResumableFix = new("tfm-fix-main", "issue", "unrealized", true, null, Repo: Repo, Approved: true,
        BaseFix: new BaseFixView(Repo, "main", SquashSha, "tfm", Runner, Now, false, null, false));

    private static readonly RunnerNode MergedIt = new("tfm", "issue", "done", false, null, Repo: Repo, LastClaimAgent: "stoat-runner",
        LastClaimSession: "sess-819");

    private static BaseFixResume? resumeOf(RunnerNode? broken = null, bool canResume = true, bool worktreeHere = true, bool transcriptThere = true,
        IReadOnlySet<string>? busy = null, RunnerNode? fix = null)
        => BaseFixes.ResumeOf(fix ?? ResumableFix, [fix ?? ResumableFix, broken ?? MergedIt], "stoat-runner", canResume, id => $"/code/bobcat-{id}",
            _ => worktreeHere, (worktree, session) => transcriptThere && worktree == "/code/bobcat-tfm" && session == "sess-819", busy ?? new HashSet<string>());

    [Fact]
    public void the_agent_that_merged_the_change_is_resumed_in_its_own_worktree_only_when_it_can_be_here()
    {
        // Its own worktree, where its session ran: Claude Code finds a session by the directory it ran in.
        resumeOf().ShouldBe(new BaseFixResume("sess-819", "/code/bobcat-tfm", "tfm"));
        BaseFixes.ResumeBranch("stoat/bobcat-net11/tfm-fix-main").ShouldBe("stoat/bobcat-net11/tfm-fix-main-resumed");

        // Its worktree is not on this machine, the launcher cannot resume, another identity claimed it, it is alive, or it has no session.
        resumeOf(worktreeHere: false).ShouldBeNull();
        resumeOf(canResume: false).ShouldBeNull();
        resumeOf(MergedIt with { LastClaimAgent = "jeremy" }).ShouldBeNull();
        resumeOf(MergedIt with { ClaimedBy = "stoat-runner" }).ShouldBeNull();
        resumeOf(busy: new HashSet<string> { "tfm" }).ShouldBeNull();
        resumeOf(MergedIt with { LastClaimSession = null }).ShouldBeNull();
        resumeOf(fix: ResumableFix with { BaseFix = null }).ShouldBeNull();
    }

    [Fact]
    public void a_resume_that_could_not_find_its_session_is_never_launched_so_never_counts_as_a_failed_attempt()
    {
        // `claude --resume` looks under ~/.claude/projects/{the cwd, encoded}: with no transcript there it finds nothing and the attempt dies.
        // So that is checked before anything is claimed or launched, and the node gets a fresh worker instead, with its attempt intact.
        resumeOf(transcriptThere: false).ShouldBeNull();

        // And the check looks where the resume would run, the merging agent's worktree, never the fix node's own.
        BaseFixes.ResumeOf(ResumableFix, [ResumableFix, MergedIt], "stoat-runner", true, id => $"/code/bobcat-{id}", _ => true,
            (worktree, _) => worktree == "/code/bobcat-tfm-fix-main", new HashSet<string>()).ShouldBeNull();
    }

    [Fact]
    public void a_fix_id_is_the_node_and_the_branch_and_never_one_already_taken()
    {
        BaseFixes.IdFor("bobcat-core-tfm", "main", []).ShouldBe("bobcat-core-tfm-fix-main");
        BaseFixes.IdFor("core", "release/1.0", []).ShouldBe("core-fix-release-1-0");
        BaseFixes.IdFor("core", "main", ["core-fix-main", "core-fix-main-2"]).ShouldBe("core-fix-main-3");
    }
}
